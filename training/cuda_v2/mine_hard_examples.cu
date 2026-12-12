/*
 * GPU Hard-Example Miner for Anak ArchV2-Pairwise (.nnue)
 *
 * Streams through a .v2bin dataset on the RTX 4090, evaluates every record with
 * an existing ArchV2 .nnue network, and writes records where |pred_prob - eval_prob|
 * exceeds --min-prob-err (and |score_cp| <= --max-abs-cp) to an output .v2bin file.
 */

#include <cuda_runtime.h>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <string>
#include <vector>

#define CUDA_CHECK(call)                                                                          \
    do {                                                                                          \
        cudaError_t err = (call);                                                                 \
        if (err != cudaSuccess) {                                                                 \
            fprintf(stderr, "CUDA Error at %s:%d: %s\n", __FILE__, __LINE__,                      \
                    cudaGetErrorString(err));                                                     \
            exit(1);                                                                              \
        }                                                                                         \
    } while (0)

static constexpr int RAW_FEATURES = 768;
static constexpr int KING_BUCKETS = 16;
static constexpr int FEATURE_COUNT = KING_BUCKETS * RAW_FEATURES;
static constexpr int OUTPUT_BUCKETS = 8;
static constexpr int HL = 1024;
static constexpr int HALF = HL / 2;
static constexpr int L1_DIM = 16;
static constexpr int L2_DIM = 32;
static constexpr int V2_QA = 255;
static constexpr int V2_QB = 64;
static constexpr int V3_QACT = 128;
static constexpr std::uint32_t MAGIC_HEADER = 0x4B414E41u;
static constexpr std::uint16_t ARCH_V2 = 0x0004u;
static constexpr std::uint16_t ARCH_DUAL_HEAD = 0x0005u;

#pragma pack(push, 1)
struct V2BinHeader {
    char magic[8];
    std::uint32_t version;
    std::uint32_t rec_size;
    std::uint64_t count;
    char reserved[40];
};

struct V2Record {
    std::uint16_t our_idx[32];
    std::uint16_t their_idx[32];
    std::int16_t score_cp;
    std::uint8_t wdl;
    std::uint8_t output_bucket;
    std::uint8_t piece_count;
    std::uint8_t our_count;
    std::uint8_t their_count;
    std::uint8_t ply;
};
#pragma pack(pop)

template <int BLOCK_DIM>
__global__ void score_err_kernel(
    const V2Record* __restrict__ batch,
    int batch_size,
    const float* __restrict__ ft_bucket,
    const float* __restrict__ ft_bias,
    const float* __restrict__ out_weight,
    const float* __restrict__ out_bias,
    float inv_eval_scale,
    float* __restrict__ out_abs_prob_err
) {
    int pos = blockIdx.x;
    if (pos >= batch_size) return;

    const V2Record& rec = batch[pos];
    int tid = threadIdx.x;

    __shared__ std::uint16_t s_our[32];
    __shared__ std::uint16_t s_their[32];
    __shared__ int s_count;
    __shared__ int s_bucket;
    __shared__ float s_warp_sums[BLOCK_DIM / 32];

    if (tid < 32) {
        s_our[tid] = rec.our_idx[tid];
        s_their[tid] = rec.their_idx[tid];
    }
    if (tid == 0) {
        s_count = rec.our_count;
        s_bucket = rec.output_bucket;
    }
    __syncthreads();

    int count = s_count;
    int bucket = s_bucket;
    const float* ow_our = out_weight + (bucket * HL);
    const float* ow_their = ow_our + HALF;

    float partial = 0.0f;
    #pragma unroll
    for (int j = tid; j < HALF; j += BLOCK_DIM) {
        int jb = j + HALF;
        float ao_a = ft_bias[j], ao_b = ft_bias[jb];
        float at_a = ao_a, at_b = ao_b;
        for (int p = 0; p < count; ++p) {
            int io = s_our[p];
            int it = s_their[p];
            ao_a += ft_bucket[io * HL + j];
            ao_b += ft_bucket[io * HL + jb];
            at_a += ft_bucket[it * HL + j];
            at_b += ft_bucket[it * HL + jb];
        }
        float co_a = fminf(fmaxf(ao_a, 0.0f), 1.0f);
        float co_b = fminf(fmaxf(ao_b, 0.0f), 1.0f);
        float ct_a = fminf(fmaxf(at_a, 0.0f), 1.0f);
        float ct_b = fminf(fmaxf(at_b, 0.0f), 1.0f);
        partial += (co_a * co_b) * ow_our[j] + (ct_a * ct_b) * ow_their[j];
    }

    for (int offset = 16; offset > 0; offset >>= 1) {
        partial += __shfl_down_sync(0xFFFFFFFFu, partial, offset);
    }
    if ((tid & 31) == 0) s_warp_sums[tid >> 5] = partial;
    __syncthreads();

    if (tid == 0) {
        float pred = out_bias[bucket];
        for (int w = 0; w < BLOCK_DIM / 32; ++w) pred += s_warp_sums[w];
        float pred_prob = 1.0f / (1.0f + expf(-pred));
        float eval_prob = 1.0f / (1.0f + expf(-static_cast<float>(rec.score_cp) * inv_eval_scale));
        out_abs_prob_err[pos] = fabsf(pred_prob - eval_prob);
    }
}

template <int BLOCK_DIM>
__global__ void score_err_dualhead_kernel(
    const V2Record* __restrict__ batch,
    int batch_size,
    const float* __restrict__ ft_bucket,
    const float* __restrict__ ft_bias,
    const float* __restrict__ skip_w,
    const float* __restrict__ l1_w,
    const float* __restrict__ l1_b,
    const float* __restrict__ l2_w,
    const float* __restrict__ l2_b,
    const float* __restrict__ out_w,
    const float* __restrict__ out_b,
    float inv_eval_scale,
    float* __restrict__ out_abs_prob_err
) {
    int pos = blockIdx.x;
    if (pos >= batch_size) return;

    const V2Record& rec = batch[pos];
    int tid = threadIdx.x;

    __shared__ std::uint16_t s_our[32];
    __shared__ std::uint16_t s_their[32];
    __shared__ int s_count;
    __shared__ int s_bucket;
    __shared__ float s_p[HL];
    __shared__ float s_l1[L1_DIM];
    __shared__ float s_l2[L2_DIM];
    __shared__ float s_warp_sums[BLOCK_DIM / 32];
    __shared__ float s_skip_val;

    if (tid < 32) {
        s_our[tid] = rec.our_idx[tid];
        s_their[tid] = rec.their_idx[tid];
    }
    if (tid == 0) {
        s_count = rec.our_count;
        s_bucket = rec.output_bucket;
    }
    __syncthreads();

    int count = s_count;
    int bucket = s_bucket;

    for (int j = tid; j < HALF; j += BLOCK_DIM) {
        int jb = j + HALF;
        float ao_a = ft_bias[j], ao_b = ft_bias[jb];
        float at_a = ao_a, at_b = ao_b;
        for (int p = 0; p < count; ++p) {
            int io = s_our[p];
            int it = s_their[p];
            ao_a += ft_bucket[io * HL + j];
            ao_b += ft_bucket[io * HL + jb];
            at_a += ft_bucket[it * HL + j];
            at_b += ft_bucket[it * HL + jb];
        }
        s_p[j] = fminf(fmaxf(ao_a, 0.0f), 1.0f) * fminf(fmaxf(ao_b, 0.0f), 1.0f);
        s_p[jb] = fminf(fmaxf(at_a, 0.0f), 1.0f) * fminf(fmaxf(at_b, 0.0f), 1.0f);
    }
    __syncthreads();

    const float* b_skip = skip_w + (bucket * HL);
    float skip_part = 0.0f;
    for (int j = tid; j < HL; j += BLOCK_DIM) skip_part += s_p[j] * b_skip[j];
    for (int offset = 16; offset > 0; offset >>= 1) skip_part += __shfl_down_sync(0xFFFFFFFFu, skip_part, offset);
    if ((tid & 31) == 0) s_warp_sums[tid >> 5] = skip_part;
    __syncthreads();
    if (tid == 0) {
        float sum = 0.0f;
        for (int w = 0; w < BLOCK_DIM / 32; ++w) sum += s_warp_sums[w];
        s_skip_val = sum;
    }

    const float* b_l1_w = l1_w + (bucket * L1_DIM * HL);
    const float* b_l1_b = l1_b + (bucket * L1_DIM);
    {
        int k = tid >> 4;
        int lane = tid & 15;
        float acc = 0.0f;
        if (k < L1_DIM) {
            const float* wk = b_l1_w + (k * HL);
            for (int j = lane; j < HL; j += 16) acc += s_p[j] * wk[j];
        }
        for (int offset = 8; offset > 0; offset >>= 1) acc += __shfl_down_sync(0xFFFFFFFFu, acc, offset);
        if (lane == 0 && k < L1_DIM) s_l1[k] = fminf(fmaxf(b_l1_b[k] + acc, 0.0f), 1.0f);
    }
    __syncthreads();

    const float* b_l2_w = l2_w + (bucket * L2_DIM * L1_DIM);
    const float* b_l2_b = l2_b + (bucket * L2_DIM);
    if (tid < L2_DIM) {
        const float* wm = b_l2_w + (tid * L1_DIM);
        float acc = b_l2_b[tid];
        #pragma unroll
        for (int k = 0; k < L1_DIM; ++k) acc += s_l1[k] * wm[k];
        s_l2[tid] = fminf(fmaxf(acc, 0.0f), 1.0f);
    }
    __syncthreads();

    if (tid == 0) {
        const float* b_out_w = out_w + (bucket * L2_DIM);
        float mlp = 0.0f;
        for (int m = 0; m < L2_DIM; ++m) mlp += s_l2[m] * b_out_w[m];
        float pred = s_skip_val + out_b[bucket] + mlp;
        float pred_prob = 1.0f / (1.0f + expf(-pred));
        float eval_prob = 1.0f / (1.0f + expf(-static_cast<float>(rec.score_cp) * inv_eval_scale));
        out_abs_prob_err[pos] = fabsf(pred_prob - eval_prob);
    }
}

int main(int argc, char** argv) {
    std::string nnue_path = "networks/anak_v1.2.16_backup.nnue";
    std::string data_path = "training/data/v2_train_300m.v2bin";
    std::string out_path = "training/data/exp3_mined_hard.v2bin";
    std::uint64_t scan_limit = 30000000;
    std::uint64_t max_out = 250000;
    float min_prob_err = 0.14f;
    int max_abs_cp = 1200;

    for (int i = 1; i < argc; ++i) {
        std::string a = argv[i];
        if (a == "--nnue" && i + 1 < argc) nnue_path = argv[++i];
        else if (a == "--data" && i + 1 < argc) data_path = argv[++i];
        else if (a == "--output" && i + 1 < argc) out_path = argv[++i];
        else if (a == "--scan" && i + 1 < argc) scan_limit = std::stoull(argv[++i]);
        else if (a == "--max-out" && i + 1 < argc) max_out = std::stoull(argv[++i]);
        else if (a == "--min-prob-err" && i + 1 < argc) min_prob_err = std::atof(argv[++i]);
        else if (a == "--max-abs-cp" && i + 1 < argc) max_abs_cp = std::atoi(argv[++i]);
    }

    // Load ArchV2 .nnue
    std::ifstream nf(nnue_path, std::ios::binary);
    if (!nf) { std::cerr << "ERROR: Cannot open " << nnue_path << "\n"; return 1; }
    std::uint32_t magic = 0, ver = 0;
    std::uint16_t arch = 0, hl_u16 = 0, ob_u16 = 0, packed = 0;
    nf.read(reinterpret_cast<char*>(&magic), 4);
    nf.read(reinterpret_cast<char*>(&ver), 4);
    nf.read(reinterpret_cast<char*>(&arch), 2);
    nf.read(reinterpret_cast<char*>(&hl_u16), 2);
    nf.read(reinterpret_cast<char*>(&ob_u16), 2);
    nf.read(reinterpret_cast<char*>(&packed), 2);
    if (magic != MAGIC_HEADER || (arch != ARCH_V2 && arch != ARCH_DUAL_HEAD) || hl_u16 != HL || ob_u16 != OUTPUT_BUCKETS) {
        std::cerr << "ERROR: Incompatible NNUE header\n"; return 1;
    }
    bool is_dual = (arch == ARCH_DUAL_HEAD);

    std::vector<std::int16_t> q_ft_w(FEATURE_COUNT * HL), q_ft_b(HL), q_ow(HL);
    nf.read(reinterpret_cast<char*>(q_ft_w.data()), q_ft_w.size() * sizeof(std::int16_t));
    nf.read(reinterpret_cast<char*>(q_ft_b.data()), q_ft_b.size() * sizeof(std::int16_t));

    std::vector<float> h_ft_bucket(FEATURE_COUNT * HL), h_ft_bias(HL);
    for (std::size_t i = 0; i < q_ft_w.size(); ++i) h_ft_bucket[i] = static_cast<float>(q_ft_w[i]) / static_cast<float>(V2_QA);
    for (int j = 0; j < HL; ++j) h_ft_bias[j] = static_cast<float>(q_ft_b[j]) / static_cast<float>(V2_QA);

    std::vector<float> h_out_w(OUTPUT_BUCKETS * HL), h_out_b(OUTPUT_BUCKETS);
    std::vector<float> h_skip(OUTPUT_BUCKETS * HL), h_l1w(OUTPUT_BUCKETS * L1_DIM * HL), h_l1b(OUTPUT_BUCKETS * L1_DIM);
    std::vector<float> h_l2w(OUTPUT_BUCKETS * L2_DIM * L1_DIM), h_l2b(OUTPUT_BUCKETS * L2_DIM), h_mlp_ow(OUTPUT_BUCKETS * L2_DIM);

    if (!is_dual) {
        for (int ob = 0; ob < OUTPUT_BUCKETS; ++ob) {
            std::int32_t q_ob = 0;
            nf.read(reinterpret_cast<char*>(q_ow.data()), q_ow.size() * sizeof(std::int16_t));
            nf.read(reinterpret_cast<char*>(&q_ob), sizeof(std::int32_t));
            for (int j = 0; j < HL; ++j) h_out_w[ob * HL + j] = static_cast<float>(q_ow[j]) / static_cast<float>(V2_QB);
            h_out_b[ob] = static_cast<float>(q_ob) / static_cast<float>(V2_QA * V2_QB);
        }
    } else {
        std::vector<std::int8_t> q_skip(HL), q_l1w(HL * L1_DIM), q_l2w(L2_DIM * L1_DIM), q_mow(L2_DIM);
        std::vector<std::int32_t> q_l1b(L1_DIM), q_l2b(L2_DIM);
        for (int ob = 0; ob < OUTPUT_BUCKETS; ++ob) {
            std::int32_t q_ob = 0;
            nf.read(reinterpret_cast<char*>(q_skip.data()), q_skip.size());
            nf.read(reinterpret_cast<char*>(q_l1w.data()), q_l1w.size());
            nf.read(reinterpret_cast<char*>(q_l1b.data()), q_l1b.size() * sizeof(std::int32_t));
            nf.read(reinterpret_cast<char*>(q_l2w.data()), q_l2w.size());
            nf.read(reinterpret_cast<char*>(q_l2b.data()), q_l2b.size() * sizeof(std::int32_t));
            nf.read(reinterpret_cast<char*>(q_mow.data()), q_mow.size());
            nf.read(reinterpret_cast<char*>(&q_ob), sizeof(std::int32_t));
            for (int j = 0; j < HL; ++j) h_skip[ob * HL + j] = static_cast<float>(q_skip[j]) / static_cast<float>(V2_QB);
            for (int c = 0; c < HL / 4; ++c)
                for (int k = 0; k < L1_DIM; ++k)
                    for (int lane = 0; lane < 4; ++lane)
                        h_l1w[(ob * L1_DIM + k) * HL + (c * 4 + lane)] = static_cast<float>(q_l1w[(c * L1_DIM + k) * 4 + lane]) / static_cast<float>(V2_QB);
            for (int k = 0; k < L1_DIM; ++k) h_l1b[ob * L1_DIM + k] = static_cast<float>(q_l1b[k]) / static_cast<float>(V3_QACT * V2_QB);
            for (int i = 0; i < L2_DIM * L1_DIM; ++i) h_l2w[ob * L2_DIM * L1_DIM + i] = static_cast<float>(q_l2w[i]) / static_cast<float>(V2_QB);
            for (int m = 0; m < L2_DIM; ++m) h_l2b[ob * L2_DIM + m] = static_cast<float>(q_l2b[m]) / static_cast<float>(V3_QACT * V2_QB);
            for (int m = 0; m < L2_DIM; ++m) h_mlp_ow[ob * L2_DIM + m] = static_cast<float>(q_mow[m]) / static_cast<float>(V2_QB);
            h_out_b[ob] = static_cast<float>(q_ob) / static_cast<float>(V3_QACT * V2_QB);
        }
    }

    float *d_ft_bucket, *d_ft_bias, *d_out_w = nullptr, *d_out_b, *d_err;
    float *d_skip = nullptr, *d_l1w = nullptr, *d_l1b = nullptr, *d_l2w = nullptr, *d_l2b = nullptr, *d_mlp_ow = nullptr;
    V2Record* d_batch;
    constexpr int BATCH = 65536;
    CUDA_CHECK(cudaMalloc(&d_ft_bucket, sizeof(float) * h_ft_bucket.size()));
    CUDA_CHECK(cudaMalloc(&d_ft_bias, sizeof(float) * h_ft_bias.size()));
    CUDA_CHECK(cudaMalloc(&d_out_b, sizeof(float) * h_out_b.size()));
    CUDA_CHECK(cudaMalloc(&d_batch, sizeof(V2Record) * BATCH));
    CUDA_CHECK(cudaMalloc(&d_err, sizeof(float) * BATCH));
    CUDA_CHECK(cudaMemcpy(d_ft_bucket, h_ft_bucket.data(), sizeof(float) * h_ft_bucket.size(), cudaMemcpyHostToDevice));
    CUDA_CHECK(cudaMemcpy(d_ft_bias, h_ft_bias.data(), sizeof(float) * h_ft_bias.size(), cudaMemcpyHostToDevice));
    CUDA_CHECK(cudaMemcpy(d_out_b, h_out_b.data(), sizeof(float) * h_out_b.size(), cudaMemcpyHostToDevice));
    if (!is_dual) {
        CUDA_CHECK(cudaMalloc(&d_out_w, sizeof(float) * h_out_w.size()));
        CUDA_CHECK(cudaMemcpy(d_out_w, h_out_w.data(), sizeof(float) * h_out_w.size(), cudaMemcpyHostToDevice));
    } else {
        CUDA_CHECK(cudaMalloc(&d_skip, sizeof(float) * h_skip.size()));
        CUDA_CHECK(cudaMalloc(&d_l1w, sizeof(float) * h_l1w.size()));
        CUDA_CHECK(cudaMalloc(&d_l1b, sizeof(float) * h_l1b.size()));
        CUDA_CHECK(cudaMalloc(&d_l2w, sizeof(float) * h_l2w.size()));
        CUDA_CHECK(cudaMalloc(&d_l2b, sizeof(float) * h_l2b.size()));
        CUDA_CHECK(cudaMalloc(&d_mlp_ow, sizeof(float) * h_mlp_ow.size()));
        CUDA_CHECK(cudaMemcpy(d_skip, h_skip.data(), sizeof(float) * h_skip.size(), cudaMemcpyHostToDevice));
        CUDA_CHECK(cudaMemcpy(d_l1w, h_l1w.data(), sizeof(float) * h_l1w.size(), cudaMemcpyHostToDevice));
        CUDA_CHECK(cudaMemcpy(d_l1b, h_l1b.data(), sizeof(float) * h_l1b.size(), cudaMemcpyHostToDevice));
        CUDA_CHECK(cudaMemcpy(d_l2w, h_l2w.data(), sizeof(float) * h_l2w.size(), cudaMemcpyHostToDevice));
        CUDA_CHECK(cudaMemcpy(d_l2b, h_l2b.data(), sizeof(float) * h_l2b.size(), cudaMemcpyHostToDevice));
        CUDA_CHECK(cudaMemcpy(d_mlp_ow, h_mlp_ow.data(), sizeof(float) * h_mlp_ow.size(), cudaMemcpyHostToDevice));
    }

    std::ifstream in(data_path, std::ios::binary);
    V2BinHeader hdr;
    in.read(reinterpret_cast<char*>(&hdr), sizeof(hdr));
    std::uint64_t to_scan = std::min<std::uint64_t>(scan_limit, hdr.count - 2000000ULL);

    std::filesystem::path p(out_path);
    if (p.has_parent_path()) std::filesystem::create_directories(p.parent_path());
    std::ofstream out(out_path, std::ios::binary | std::ios::out | std::ios::trunc);
    V2BinHeader out_hdr{};
    std::memcpy(out_hdr.magic, "ANAKV2BN", 8);
    out_hdr.version = 1;
    out_hdr.rec_size = sizeof(V2Record);
    out_hdr.count = 0;
    out.write(reinterpret_cast<char*>(&out_hdr), sizeof(out_hdr));

    std::vector<V2Record> h_batch(BATCH);
    std::vector<float> h_err(BATCH);
    std::vector<V2Record> kept;
    kept.reserve(BATCH);

    std::uint64_t scanned = 0, written = 0, pos_cnt = 0, neg_cnt = 0;
    auto t0 = std::chrono::steady_clock::now();

    while (scanned < to_scan && written < max_out) {
        int bs = static_cast<int>(std::min<std::uint64_t>(BATCH, to_scan - scanned));
        in.read(reinterpret_cast<char*>(h_batch.data()), bs * sizeof(V2Record));
        CUDA_CHECK(cudaMemcpy(d_batch, h_batch.data(), bs * sizeof(V2Record), cudaMemcpyHostToDevice));
        if (!is_dual) {
            score_err_kernel<256><<<bs, 256>>>(d_batch, bs, d_ft_bucket, d_ft_bias, d_out_w, d_out_b, 1.0f / 400.0f, d_err);
        } else {
            score_err_dualhead_kernel<256><<<bs, 256>>>(d_batch, bs, d_ft_bucket, d_ft_bias, d_skip, d_l1w, d_l1b, d_l2w, d_l2b, d_mlp_ow, d_out_b, 1.0f / 400.0f, d_err);
        }
        CUDA_CHECK(cudaMemcpy(h_err.data(), d_err, bs * sizeof(float), cudaMemcpyDeviceToHost));

        kept.clear();
        for (int i = 0; i < bs && written + kept.size() < max_out; ++i) {
            int sc = h_batch[i].score_cp;
            if (std::abs(sc) <= max_abs_cp && h_err[i] >= min_prob_err) {
                kept.push_back(h_batch[i]);
                if (sc > 0) pos_cnt++; else if (sc < 0) neg_cnt++;
            }
        }
        if (!kept.empty()) {
            out.write(reinterpret_cast<const char*>(kept.data()), kept.size() * sizeof(V2Record));
            written += kept.size();
        }
        scanned += bs;
    }

    out_hdr.count = written;
    out.seekp(0, std::ios::beg);
    out.write(reinterpret_cast<const char*>(&out_hdr), sizeof(out_hdr));
    out.close();

    double dt = std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();
    std::cout << "[+] Mined " << written << " hard examples from " << scanned << " scanned records in "
              << std::fixed << std::setprecision(2) << dt << "s (min_prob_err=" << min_prob_err
              << ", pos=" << pos_cnt << ", neg=" << neg_cnt << ") -> " << out_path << "\n";
    return 0;
}
