/*
 * Anak Native CUDA ArchV3 Trainer (RTX 4090 / sm_89 optimized)
 *
 * Architecture ArchV3 (0x0005):
 *   (16x768 -> HL=1024) x 2 -> PairwiseMul(512x2 = 1024)
 *     -> Bucketed [Skip(1024 -> 1) + MLP(1024 -> 16 -> 32 -> 1)] x 8
 *
 * Features:
 *   - Factorized FT (ft_bucket + ft_base, folded at export -> 0 runtime cost)
 *   - GPU-side EMA (decay = 0.999) evaluated on validation and exported
 *   - Power-scaled WDL Sigmoid Loss (default p = 2.5) + WDL annealing
 *   - Direct export to Anak ArchV3 (0x0005) binary .nnue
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
#include <random>
#include <string>
#include <thread>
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
static constexpr int HALF_HL = HL / 2;
static constexpr int L1_DIM = 16;
static constexpr int L2_DIM = 32;

static constexpr int V3_QA = 255;
static constexpr int V3_QW = 64;
static constexpr int V3_QACT = 128;

static constexpr std::uint32_t MAGIC_HEADER = 0x4B414E41u;
static constexpr std::uint32_t FORMAT_VERSION = 1u;
static constexpr std::uint16_t ARCH_V3 = 0x0005u;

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

static_assert(sizeof(V2BinHeader) == 64, "Header must be 64 bytes");
static_assert(sizeof(V2Record) == 136, "Record must be 136 bytes");

template <int BLOCK_DIM>
__global__ void forward_v3_kernel(
    const V2Record* __restrict__ batch,
    int batch_size,
    const float* __restrict__ ft_bucket,
    const float* __restrict__ ft_base,
    const float* __restrict__ ft_bias,
    const float* __restrict__ skip_w,  // [OUTPUT_BUCKETS * HL]
    const float* __restrict__ l1_w,    // [OUTPUT_BUCKETS * L1_DIM * HL]
    const float* __restrict__ l1_b,    // [OUTPUT_BUCKETS * L1_DIM]
    const float* __restrict__ l2_w,    // [OUTPUT_BUCKETS * L2_DIM * L1_DIM]
    const float* __restrict__ l2_b,    // [OUTPUT_BUCKETS * L2_DIM]
    const float* __restrict__ out_w,   // [OUTPUT_BUCKETS * L2_DIM]
    const float* __restrict__ out_b,   // [OUTPUT_BUCKETS]
    float* __restrict__ acc_our_out,
    float* __restrict__ acc_their_out,
    float* __restrict__ p_out,         // [batch_size * HL]
    float* __restrict__ l1_out,        // [batch_size * L1_DIM]
    float* __restrict__ l2_out,        // [batch_size * L2_DIM]
    float* __restrict__ grad_pred_out,
    float* __restrict__ grad_skip_out,
    float* __restrict__ loss_sum_out,
    float wdl_weight,
    float inv_eval_scale,
    float loss_power,
    float skip_aux_weight,
    bool compute_grad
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
    float* dst_o = acc_our_out + (static_cast<std::size_t>(pos) * HL);
    float* dst_t = acc_their_out + (static_cast<std::size_t>(pos) * HL);

    // 1. FT + Pairwise Mul -> s_p[0..1023]
    for (int j = tid; j < HALF_HL; j += BLOCK_DIM) {
        int jb = j + HALF_HL;
        float ao_a = ft_bias[j], ao_b = ft_bias[jb];
        float at_a = ao_a, at_b = ao_b;
        for (int p = 0; p < count; ++p) {
            int io = s_our[p];
            int it = s_their[p];
            int io_base = io % RAW_FEATURES;
            int it_base = it % RAW_FEATURES;
            ao_a += ft_bucket[io * HL + j] + ft_base[io_base * HL + j];
            ao_b += ft_bucket[io * HL + jb] + ft_base[io_base * HL + jb];
            at_a += ft_bucket[it * HL + j] + ft_base[it_base * HL + j];
            at_b += ft_bucket[it * HL + jb] + ft_base[it_base * HL + jb];
        }
        if (compute_grad) {
            dst_o[j] = ao_a;
            dst_o[jb] = ao_b;
            dst_t[j] = at_a;
            dst_t[jb] = at_b;
        }
        float po = fminf(fmaxf(ao_a, 0.0f), 1.0f) * fminf(fmaxf(ao_b, 0.0f), 1.0f);
        float pt = fminf(fmaxf(at_a, 0.0f), 1.0f) * fminf(fmaxf(at_b, 0.0f), 1.0f);
        s_p[j] = po;
        s_p[jb] = pt;
        if (compute_grad) {
            float* gp = p_out + (static_cast<std::size_t>(pos) * HL);
            gp[j] = po;
            gp[jb] = pt;
        }
    }
    __syncthreads();

    // 2. Skip Connection: dot(s_p, skip_w[bucket])
    const float* b_skip = skip_w + (bucket * HL);
    float skip_part = 0.0f;
    for (int j = tid; j < HL; j += BLOCK_DIM) {
        skip_part += s_p[j] * b_skip[j];
    }
    for (int offset = 16; offset > 0; offset >>= 1) {
        skip_part += __shfl_down_sync(0xFFFFFFFFu, skip_part, offset);
    }
    if ((tid & 31) == 0) s_warp_sums[tid >> 5] = skip_part;
    __syncthreads();

    __shared__ float s_skip_val;
    if (tid == 0) {
        float sum = 0.0f;
        for (int w = 0; w < BLOCK_DIM / 32; ++w) sum += s_warp_sums[w];
        s_skip_val = sum;
    }

    // 3. L1: 1024 -> 16 (use 16 warps/groups or 16 threads? With 256 threads, 16 groups of 16 threads!)
    const float* b_l1_w = l1_w + (bucket * L1_DIM * HL);
    const float* b_l1_b = l1_b + (bucket * L1_DIM);
    {
        int k = tid >> 4;     // 0..15
        int lane = tid & 15;  // 0..15
        float acc = 0.0f;
        if (k < L1_DIM) {
            const float* wk = b_l1_w + (k * HL);
            for (int j = lane; j < HL; j += 16) {
                acc += s_p[j] * wk[j];
            }
        }
        for (int offset = 8; offset > 0; offset >>= 1) {
            acc += __shfl_down_sync(0xFFFFFFFFu, acc, offset);
        }
        if (lane == 0 && k < L1_DIM) {
            float v = fminf(fmaxf(b_l1_b[k] + acc, 0.0f), 1.0f);
            s_l1[k] = v;
            if (compute_grad) l1_out[pos * L1_DIM + k] = v;
        }
    }
    __syncthreads();

    // 4. L2: 16 -> 32 (threads 0..31 each compute 1 neuron)
    const float* b_l2_w = l2_w + (bucket * L2_DIM * L1_DIM);
    const float* b_l2_b = l2_b + (bucket * L2_DIM);
    if (tid < L2_DIM) {
        const float* wm = b_l2_w + (tid * L1_DIM);
        float acc = b_l2_b[tid];
        #pragma unroll
        for (int k = 0; k < L1_DIM; ++k) {
            acc += s_l1[k] * wm[k];
        }
        float v = fminf(fmaxf(acc, 0.0f), 1.0f);
        s_l2[tid] = v;
        if (compute_grad) l2_out[pos * L2_DIM + tid] = v;
    }
    __syncthreads();

    // 5. Final Output + Co-Calibrated Dual-Head Loss (Full = Skip + MLP, Fast = Skip)
    if (tid == 0) {
        const float* b_out_w = out_w + (bucket * L2_DIM);
        float mlp_res = 0.0f;
        for (int m = 0; m < L2_DIM; ++m) {
            mlp_res += s_l2[m] * b_out_w[m];
        }
        float pred_skip = s_skip_val + out_b[bucket];
        float pred = pred_skip + mlp_res;
        float pred_prob = 1.0f / (1.0f + expf(-pred));
        float eval_prob = 1.0f / (1.0f + expf(-static_cast<float>(rec.score_cp) * inv_eval_scale));
        float game_wdl = 0.5f * static_cast<float>(rec.wdl);
        float target_prob = (1.0f - wdl_weight) * eval_prob + wdl_weight * game_wdl;
        float diff = pred_prob - target_prob;
        float abs_diff = fabsf(diff);
        float sample_loss = (loss_power == 2.0f) ? (diff * diff) : powf(abs_diff, loss_power);
        atomicAdd(loss_sum_out, sample_loss);
        if (compute_grad) {
            float dloss_dprob = (loss_power == 2.0f)
                ? (2.0f * diff)
                : (loss_power * copysignf(powf(fmaxf(abs_diff, 1e-7f), loss_power - 1.0f), diff));
            grad_pred_out[pos] = (dloss_dprob / static_cast<float>(batch_size)) * pred_prob * (1.0f - pred_prob);

            if (skip_aux_weight > 0.0f) {
                float skip_prob = 1.0f / (1.0f + expf(-pred_skip));
                float sdiff = skip_prob - target_prob;
                float sabs = fabsf(sdiff);
                float sdloss = (loss_power == 2.0f)
                    ? (2.0f * sdiff)
                    : (loss_power * copysignf(powf(fmaxf(sabs, 1e-7f), loss_power - 1.0f), sdiff));
                grad_skip_out[pos] = skip_aux_weight * (sdloss / static_cast<float>(batch_size)) * skip_prob * (1.0f - skip_prob);
            } else {
                grad_skip_out[pos] = 0.0f;
            }
        }
    }
}

template <int BLOCK_DIM>
__global__ void backward_v3_kernel(
    const V2Record* __restrict__ batch,
    int batch_size,
    const float* __restrict__ skip_w,
    const float* __restrict__ l1_w,
    const float* __restrict__ l2_w,
    const float* __restrict__ out_w,
    const float* __restrict__ acc_our,
    const float* __restrict__ acc_their,
    const float* __restrict__ p_in,
    const float* __restrict__ l1_in,
    const float* __restrict__ l2_in,
    const float* __restrict__ grad_pred,
    const float* __restrict__ grad_skip,
    float* __restrict__ g_ft_bucket,
    float* __restrict__ g_ft_base,
    float* __restrict__ g_ft_bias,
    float* __restrict__ g_skip_w,
    float* __restrict__ g_l1_w,
    float* __restrict__ g_l1_b,
    float* __restrict__ g_l2_w,
    float* __restrict__ g_l2_b,
    float* __restrict__ g_out_w,
    float* __restrict__ g_out_b
) {
    int pos = blockIdx.x;
    if (pos >= batch_size) return;

    const V2Record& rec = batch[pos];
    int tid = threadIdx.x;

    __shared__ std::uint16_t s_our[32];
    __shared__ std::uint16_t s_their[32];
    __shared__ int s_count;
    __shared__ int s_bucket;
    __shared__ float s_dp;
    __shared__ float s_ds;
    __shared__ float s_dl2[L2_DIM];
    __shared__ float s_dl1[L1_DIM];

    if (tid < 32) {
        s_our[tid] = rec.our_idx[tid];
        s_their[tid] = rec.their_idx[tid];
    }
    if (tid == 0) {
        s_count = rec.our_count;
        s_bucket = rec.output_bucket;
        s_dp = grad_pred[pos];
        s_ds = grad_skip[pos];
        atomicAdd(&g_out_b[s_bucket], s_dp + s_ds);
    }
    __syncthreads();

    int count = s_count;
    int bucket = s_bucket;
    float dp = s_dp;
    float dp_skip = s_dp + s_ds;

    const float* p_pos = p_in + (static_cast<std::size_t>(pos) * HL);
    const float* l1_pos = l1_in + (static_cast<std::size_t>(pos) * L1_DIM);
    const float* l2_pos = l2_in + (static_cast<std::size_t>(pos) * L2_DIM);

    const float* b_out_w = out_w + (bucket * L2_DIM);
    float* g_b_out_w = g_out_w + (bucket * L2_DIM);
    const float* b_l2_w = l2_w + (bucket * L2_DIM * L1_DIM);
    float* g_b_l2_w = g_l2_w + (bucket * L2_DIM * L1_DIM);
    float* g_b_l2_b = g_l2_b + (bucket * L2_DIM);

    // 1. Backprop Out -> L2
    if (tid < L2_DIM) {
        float l2v = l2_pos[tid];
        atomicAdd(&g_b_out_w[tid], dp * l2v);
        float dl2 = (l2v > 0.0f && l2v < 1.0f) ? (dp * b_out_w[tid]) : 0.0f;
        s_dl2[tid] = dl2;
        if (dl2 != 0.0f) {
            atomicAdd(&g_b_l2_b[tid], dl2);
        }
    }
    __syncthreads();

    // 2. Backprop L2 -> L1 (16 threads)
    if (tid < L1_DIM) {
        float l1v = l1_pos[tid];
        float sum = 0.0f;
        for (int m = 0; m < L2_DIM; ++m) {
            float dl2 = s_dl2[m];
            if (dl2 != 0.0f) {
                atomicAdd(&g_b_l2_w[m * L1_DIM + tid], dl2 * l1v);
                sum += dl2 * b_l2_w[m * L1_DIM + tid];
            }
        }
        float dl1 = (l1v > 0.0f && l1v < 1.0f) ? sum : 0.0f;
        s_dl1[tid] = dl1;
        if (dl1 != 0.0f) {
            atomicAdd(&g_l1_b[bucket * L1_DIM + tid], dl1);
        }
    }
    __syncthreads();

    // 3. Backprop Skip + L1 -> p[0..1023] -> FT
    const float* b_skip_w = skip_w + (bucket * HL);
    float* g_b_skip_w = g_skip_w + (bucket * HL);
    const float* b_l1_w = l1_w + (bucket * L1_DIM * HL);
    float* g_b_l1_w = g_l1_w + (bucket * L1_DIM * HL);

    const float* src_o = acc_our + (static_cast<std::size_t>(pos) * HL);
    const float* src_t = acc_their + (static_cast<std::size_t>(pos) * HL);

    for (int j = tid; j < HALF_HL; j += BLOCK_DIM) {
        int jb = j + HALF_HL;

        // Gradient wrt p[j] (our) and p[jb] (their)
        float gp_o = dp_skip * b_skip_w[j];
        float gp_t = dp_skip * b_skip_w[jb];
        float po = p_pos[j];
        float pt = p_pos[jb];
        atomicAdd(&g_b_skip_w[j], dp_skip * po);
        atomicAdd(&g_b_skip_w[jb], dp_skip * pt);

        for (int k = 0; k < L1_DIM; ++k) {
            float dl1 = s_dl1[k];
            if (dl1 != 0.0f) {
                if (po > 0.0f) atomicAdd(&g_b_l1_w[k * HL + j], dl1 * po);
                if (pt > 0.0f) atomicAdd(&g_b_l1_w[k * HL + jb], dl1 * pt);
                gp_o += dl1 * b_l1_w[k * HL + j];
                gp_t += dl1 * b_l1_w[k * HL + jb];
            }
        }

        // Our perspective
        float ao_a = src_o[j], ao_b = src_o[jb];
        if (ao_a > 0.0f && ao_b > 0.0f) {
            float ca = fminf(ao_a, 1.0f);
            float cb = fminf(ao_b, 1.0f);
            if (ao_a < 1.0f) {
                float ga = gp_o * cb;
                atomicAdd(&g_ft_bias[j], ga);
                for (int p = 0; p < count; ++p) {
                    int io = s_our[p];
                    atomicAdd(&g_ft_bucket[io * HL + j], ga);
                    atomicAdd(&g_ft_base[(io % RAW_FEATURES) * HL + j], ga);
                }
            }
            if (ao_b < 1.0f) {
                float gb = gp_o * ca;
                atomicAdd(&g_ft_bias[jb], gb);
                for (int p = 0; p < count; ++p) {
                    int io = s_our[p];
                    atomicAdd(&g_ft_bucket[io * HL + jb], gb);
                    atomicAdd(&g_ft_base[(io % RAW_FEATURES) * HL + jb], gb);
                }
            }
        }

        // Their perspective
        float at_a = src_t[j], at_b = src_t[jb];
        if (at_a > 0.0f && at_b > 0.0f) {
            float ca = fminf(at_a, 1.0f);
            float cb = fminf(at_b, 1.0f);
            if (at_a < 1.0f) {
                float ga = gp_t * cb;
                atomicAdd(&g_ft_bias[j], ga);
                for (int p = 0; p < count; ++p) {
                    int it = s_their[p];
                    atomicAdd(&g_ft_bucket[it * HL + j], ga);
                    atomicAdd(&g_ft_base[(it % RAW_FEATURES) * HL + j], ga);
                }
            }
            if (at_b < 1.0f) {
                float gb = gp_t * ca;
                atomicAdd(&g_ft_bias[jb], gb);
                for (int p = 0; p < count; ++p) {
                    int it = s_their[p];
                    atomicAdd(&g_ft_bucket[it * HL + jb], gb);
                    atomicAdd(&g_ft_base[(it % RAW_FEATURES) * HL + jb], gb);
                }
            }
        }
    }
}

__global__ void adam_ema_step_kernel(
    float* __restrict__ param,
    float* __restrict__ ema,
    float* __restrict__ grad,
    float* __restrict__ m,
    float* __restrict__ v,
    int n,
    float lr,
    float inv_bc1,
    float inv_bc2,
    float ema_decay,
    float clamp_abs
) {
    int i = blockIdx.x * blockDim.x + threadIdx.x;
    if (i >= n) return;

    float g = grad[i];
    grad[i] = 0.0f;

    float mi = 0.9f * m[i] + 0.1f * g;
    float vi = 0.999f * v[i] + 0.001f * g * g;
    m[i] = mi;
    v[i] = vi;

    float p = param[i] - lr * (mi * inv_bc1) / (sqrtf(vi * inv_bc2) + 1e-8f);
    if (clamp_abs > 0.0f) {
        p = fminf(fmaxf(p, -clamp_abs), clamp_abs);
    }
    param[i] = p;
    ema[i] = ema_decay * ema[i] + (1.0f - ema_decay) * p;
}

struct ParamBuffer {
    int n = 0;
    float* d_param = nullptr;
    float* d_ema = nullptr;
    float* d_grad = nullptr;
    float* d_m = nullptr;
    float* d_v = nullptr;
    float clamp_abs = 0.0f;

    void allocate(int count, float clamp = 0.0f) {
        n = count;
        clamp_abs = clamp;
        CUDA_CHECK(cudaMalloc(&d_param, sizeof(float) * n));
        CUDA_CHECK(cudaMalloc(&d_ema, sizeof(float) * n));
        CUDA_CHECK(cudaMalloc(&d_grad, sizeof(float) * n));
        CUDA_CHECK(cudaMalloc(&d_m, sizeof(float) * n));
        CUDA_CHECK(cudaMalloc(&d_v, sizeof(float) * n));
        CUDA_CHECK(cudaMemset(d_grad, 0, sizeof(float) * n));
        CUDA_CHECK(cudaMemset(d_m, 0, sizeof(float) * n));
        CUDA_CHECK(cudaMemset(d_v, 0, sizeof(float) * n));
    }

    void upload(const std::vector<float>& host) {
        CUDA_CHECK(cudaMemcpy(d_param, host.data(), sizeof(float) * n, cudaMemcpyHostToDevice));
        CUDA_CHECK(cudaMemcpy(d_ema, host.data(), sizeof(float) * n, cudaMemcpyHostToDevice));
    }

    void download_ema(std::vector<float>& host) const {
        host.resize(n);
        CUDA_CHECK(cudaMemcpy(host.data(), d_ema, sizeof(float) * n, cudaMemcpyDeviceToHost));
    }

    void step(float lr, float inv_bc1, float inv_bc2, float ema_decay) {
        int threads = 256;
        int blocks = (n + threads - 1) / threads;
        adam_ema_step_kernel<<<blocks, threads>>>(d_param, d_ema, d_grad, d_m, d_v, n, lr, inv_bc1, inv_bc2, ema_decay, clamp_abs);
    }

    void free_all() {
        if (d_param) cudaFree(d_param);
        if (d_ema) cudaFree(d_ema);
        if (d_grad) cudaFree(d_grad);
        if (d_m) cudaFree(d_m);
        if (d_v) cudaFree(d_v);
    }
};

void export_v3_nnue(
    const std::string& out_path,
    const ParamBuffer& ft_bucket,
    const ParamBuffer& ft_base,
    const ParamBuffer& ft_bias,
    const ParamBuffer& skip_w,
    const ParamBuffer& l1_w,
    const ParamBuffer& l1_b,
    const ParamBuffer& l2_w,
    const ParamBuffer& l2_b,
    const ParamBuffer& out_w,
    const ParamBuffer& out_b
) {
    std::vector<float> h_ft_bucket, h_ft_base, h_ft_bias;
    std::vector<float> h_skip_w, h_l1_w, h_l1_b, h_l2_w, h_l2_b, h_out_w, h_out_b;
    ft_bucket.download_ema(h_ft_bucket);
    ft_base.download_ema(h_ft_base);
    ft_bias.download_ema(h_ft_bias);
    skip_w.download_ema(h_skip_w);
    l1_w.download_ema(h_l1_w);
    l1_b.download_ema(h_l1_b);
    l2_w.download_ema(h_l2_w);
    l2_b.download_ema(h_l2_b);
    out_w.download_ema(h_out_w);
    out_b.download_ema(h_out_b);

    std::vector<std::int16_t> q_ft_w(FEATURE_COUNT * HL);
    for (int b = 0; b < KING_BUCKETS; ++b) {
        for (int f = 0; f < RAW_FEATURES; ++f) {
            int dst_row = (b * RAW_FEATURES + f) * HL;
            int base_row = f * HL;
            for (int j = 0; j < HL; ++j) {
                float w = h_ft_bucket[dst_row + j] + h_ft_base[base_row + j];
                int q = static_cast<int>(std::lround(w * V3_QA));
                q_ft_w[dst_row + j] = static_cast<std::int16_t>(std::clamp(q, -32768, 32767));
            }
        }
    }

    std::vector<std::int16_t> q_ft_b(HL);
    for (int j = 0; j < HL; ++j) {
        int q = static_cast<int>(std::lround(h_ft_bias[j] * V3_QA));
        q_ft_b[j] = static_cast<std::int16_t>(std::clamp(q, -32768, 32767));
    }

    std::filesystem::path p(out_path);
    if (p.has_parent_path()) std::filesystem::create_directories(p.parent_path());
    std::ofstream f(out_path, std::ios::binary | std::ios::out | std::ios::trunc);
    if (!f) {
        std::cerr << "ERROR: Could not open output path " << out_path << "\n";
        return;
    }

    std::uint16_t hl_u16 = static_cast<std::uint16_t>(HL);
    std::uint16_t ob_u16 = static_cast<std::uint16_t>(OUTPUT_BUCKETS);
    std::uint16_t packed = static_cast<std::uint16_t>((1 << 8) | (KING_BUCKETS & 0xFF));
    f.write(reinterpret_cast<const char*>(&MAGIC_HEADER), 4);
    f.write(reinterpret_cast<const char*>(&FORMAT_VERSION), 4);
    f.write(reinterpret_cast<const char*>(&ARCH_V3), 2);
    f.write(reinterpret_cast<const char*>(&hl_u16), 2);
    f.write(reinterpret_cast<const char*>(&ob_u16), 2);
    f.write(reinterpret_cast<const char*>(&packed), 2);

    f.write(reinterpret_cast<const char*>(q_ft_w.data()), q_ft_w.size() * sizeof(std::int16_t));
    f.write(reinterpret_cast<const char*>(q_ft_b.data()), q_ft_b.size() * sizeof(std::int16_t));

    auto quant_i8 = [](float v) -> std::int8_t {
        int q = static_cast<int>(std::lround(v * V3_QW));
        return static_cast<std::int8_t>(std::clamp(q, -127, 127));
    };
    auto quant_i32 = [](float v) -> std::int32_t {
        return static_cast<std::int32_t>(std::lround(v * (V3_QACT * V3_QW)));
    };

    for (int ob = 0; ob < OUTPUT_BUCKETS; ++ob) {
        // 1. skip_w [HL] int8
        std::vector<std::int8_t> q_skip(HL);
        for (int j = 0; j < HL; ++j) q_skip[j] = quant_i8(h_skip_w[ob * HL + j]);
        f.write(reinterpret_cast<const char*>(q_skip.data()), q_skip.size());

        // 2. l1_w transposed [HL/4][L1_DIM][4] int8 for fast NNZ sparse matmul
        std::vector<std::int8_t> q_l1w(HL * L1_DIM);
        for (int c = 0; c < HL / 4; ++c) {
            for (int k = 0; k < L1_DIM; ++k) {
                for (int lane = 0; lane < 4; ++lane) {
                    int j = c * 4 + lane;
                    q_l1w[(c * L1_DIM + k) * 4 + lane] = quant_i8(h_l1_w[(ob * L1_DIM + k) * HL + j]);
                }
            }
        }
        f.write(reinterpret_cast<const char*>(q_l1w.data()), q_l1w.size());

        // 3. l1_b [L1_DIM] int32
        std::vector<std::int32_t> q_l1b(L1_DIM);
        for (int k = 0; k < L1_DIM; ++k) q_l1b[k] = quant_i32(h_l1_b[ob * L1_DIM + k]);
        f.write(reinterpret_cast<const char*>(q_l1b.data()), q_l1b.size() * sizeof(std::int32_t));

        // 4. l2_w [L2_DIM * L1_DIM] int8
        std::vector<std::int8_t> q_l2w(L2_DIM * L1_DIM);
        for (int i = 0; i < L2_DIM * L1_DIM; ++i) q_l2w[i] = quant_i8(h_l2_w[ob * L2_DIM * L1_DIM + i]);
        f.write(reinterpret_cast<const char*>(q_l2w.data()), q_l2w.size());

        // 5. l2_b [L2_DIM] int32
        std::vector<std::int32_t> q_l2b(L2_DIM);
        for (int m = 0; m < L2_DIM; ++m) q_l2b[m] = quant_i32(h_l2_b[ob * L2_DIM + m]);
        f.write(reinterpret_cast<const char*>(q_l2b.data()), q_l2b.size() * sizeof(std::int32_t));

        // 6. out_w [L2_DIM] int8
        std::vector<std::int8_t> q_ow(L2_DIM);
        for (int m = 0; m < L2_DIM; ++m) q_ow[m] = quant_i8(h_out_w[ob * L2_DIM + m]);
        f.write(reinterpret_cast<const char*>(q_ow.data()), q_ow.size());

        // 7. out_b [1] int32
        std::int32_t q_ob = quant_i32(h_out_b[ob]);
        f.write(reinterpret_cast<const char*>(&q_ob), sizeof(std::int32_t));
    }

    f.close();
    std::cout << "  --> Exported ArchV3 (16x768 -> 1024 -> [Skip + 16 -> 32 -> 1]x8) [EMA] to " << out_path << "\n" << std::flush;
}

bool load_v3_nnue_into_params(
    const std::string& nnue_path,
    ParamBuffer& ft_bucket,
    ParamBuffer& ft_base,
    ParamBuffer& ft_bias,
    ParamBuffer& skip_w,
    ParamBuffer& l1_w,
    ParamBuffer& l1_b,
    ParamBuffer& l2_w,
    ParamBuffer& l2_b,
    ParamBuffer& out_w,
    ParamBuffer& out_b
) {
    std::ifstream f(nnue_path, std::ios::binary);
    if (!f) {
        std::cerr << "ERROR: Cannot open init NNUE: " << nnue_path << "\n";
        return false;
    }
    std::uint32_t magic = 0, ver = 0;
    std::uint16_t arch = 0, hl = 0, ob = 0, packed = 0;
    f.read(reinterpret_cast<char*>(&magic), 4);
    f.read(reinterpret_cast<char*>(&ver), 4);
    f.read(reinterpret_cast<char*>(&arch), 2);
    f.read(reinterpret_cast<char*>(&hl), 2);
    f.read(reinterpret_cast<char*>(&ob), 2);
    f.read(reinterpret_cast<char*>(&packed), 2);
    if (!f || magic != MAGIC_HEADER || arch != ARCH_V3 || hl != HL || ob != OUTPUT_BUCKETS) {
        std::cerr << "ERROR: Incompatible Dual-Head NNUE header in " << nnue_path << "\n";
        return false;
    }

    std::vector<std::int16_t> q_ft_w(FEATURE_COUNT * HL);
    std::vector<std::int16_t> q_ft_b(HL);
    f.read(reinterpret_cast<char*>(q_ft_w.data()), q_ft_w.size() * sizeof(std::int16_t));
    f.read(reinterpret_cast<char*>(q_ft_b.data()), q_ft_b.size() * sizeof(std::int16_t));

    std::vector<float> h_ft_bucket(FEATURE_COUNT * HL), h_ft_bias(HL);
    for (std::size_t i = 0; i < q_ft_w.size(); ++i) h_ft_bucket[i] = static_cast<float>(q_ft_w[i]) / static_cast<float>(V3_QA);
    for (int j = 0; j < HL; ++j) h_ft_bias[j] = static_cast<float>(q_ft_b[j]) / static_cast<float>(V3_QA);

    std::vector<float> h_skip(OUTPUT_BUCKETS * HL);
    std::vector<float> h_l1w(OUTPUT_BUCKETS * L1_DIM * HL);
    std::vector<float> h_l1b(OUTPUT_BUCKETS * L1_DIM);
    std::vector<float> h_l2w(OUTPUT_BUCKETS * L2_DIM * L1_DIM);
    std::vector<float> h_l2b(OUTPUT_BUCKETS * L2_DIM);
    std::vector<float> h_ow(OUTPUT_BUCKETS * L2_DIM);
    std::vector<float> h_ob(OUTPUT_BUCKETS);

    std::vector<std::int8_t> q_skip(HL), q_l1w(HL * L1_DIM), q_l2w(L2_DIM * L1_DIM), q_ow(L2_DIM);
    std::vector<std::int32_t> q_l1b(L1_DIM), q_l2b(L2_DIM);
    for (int b = 0; b < OUTPUT_BUCKETS; ++b) {
        std::int32_t q_ob = 0;
        f.read(reinterpret_cast<char*>(q_skip.data()), q_skip.size());
        f.read(reinterpret_cast<char*>(q_l1w.data()), q_l1w.size());
        f.read(reinterpret_cast<char*>(q_l1b.data()), q_l1b.size() * sizeof(std::int32_t));
        f.read(reinterpret_cast<char*>(q_l2w.data()), q_l2w.size());
        f.read(reinterpret_cast<char*>(q_l2b.data()), q_l2b.size() * sizeof(std::int32_t));
        f.read(reinterpret_cast<char*>(q_ow.data()), q_ow.size());
        f.read(reinterpret_cast<char*>(&q_ob), sizeof(std::int32_t));

        for (int j = 0; j < HL; ++j) h_skip[b * HL + j] = static_cast<float>(q_skip[j]) / static_cast<float>(V3_QW);
        for (int c = 0; c < HL / 4; ++c)
            for (int k = 0; k < L1_DIM; ++k)
                for (int lane = 0; lane < 4; ++lane)
                    h_l1w[(b * L1_DIM + k) * HL + (c * 4 + lane)] = static_cast<float>(q_l1w[(c * L1_DIM + k) * 4 + lane]) / static_cast<float>(V3_QW);
        for (int k = 0; k < L1_DIM; ++k) h_l1b[b * L1_DIM + k] = static_cast<float>(q_l1b[k]) / static_cast<float>(V3_QACT * V3_QW);
        for (int i = 0; i < L2_DIM * L1_DIM; ++i) h_l2w[b * L2_DIM * L1_DIM + i] = static_cast<float>(q_l2w[i]) / static_cast<float>(V3_QW);
        for (int m = 0; m < L2_DIM; ++m) h_l2b[b * L2_DIM + m] = static_cast<float>(q_l2b[m]) / static_cast<float>(V3_QACT * V3_QW);
        for (int m = 0; m < L2_DIM; ++m) h_ow[b * L2_DIM + m] = static_cast<float>(q_ow[m]) / static_cast<float>(V3_QW);
        h_ob[b] = static_cast<float>(q_ob) / static_cast<float>(V3_QACT * V3_QW);
    }

    if (!f) {
        std::cerr << "ERROR: Truncated Dual-Head NNUE file: " << nnue_path << "\n";
        return false;
    }

    ft_bucket.upload(h_ft_bucket);
    ft_base.upload(std::vector<float>(RAW_FEATURES * HL, 0.0f));
    ft_bias.upload(h_ft_bias);
    skip_w.upload(h_skip);
    l1_w.upload(h_l1w);
    l1_b.upload(h_l1b);
    l2_w.upload(h_l2w);
    l2_b.upload(h_l2b);
    out_w.upload(h_ow);
    out_b.upload(h_ob);
    std::cout << "[+] Warm-started Dual-Head weights from " << nnue_path << "\n" << std::flush;
    return true;
}

int main(int argc, char** argv) {
    std::string data_path = "training/data/v2_train_300m.v2bin";
    std::string extra_data_path = "";
    int extra_repeat = 1;
    std::string init_nnue_path = "";
    std::string out_path = "networks/dual_head/anak.nnue";
    int epochs = 12;
    int batch_size = 16384;
    float lr_start = 1.0e-3f;
    float lr_end = 1.0e-5f;
    float wdl_start = 0.15f;
    float wdl_end = 0.35f;
    float eval_scale = 400.0f;
    float loss_power = 2.5f;
    float skip_aux_weight = 0.20f;

    for (int i = 1; i < argc; ++i) {
        std::string a = argv[i];
        if (a == "--data" && i + 1 < argc) data_path = argv[++i];
        else if (a == "--extra-data" && i + 1 < argc) extra_data_path = argv[++i];
        else if (a == "--extra-repeat" && i + 1 < argc) extra_repeat = std::atoi(argv[++i]);
        else if (a == "--init-nnue" && i + 1 < argc) init_nnue_path = argv[++i];
        else if (a == "--output" && i + 1 < argc) out_path = argv[++i];
        else if (a == "--epochs" && i + 1 < argc) epochs = std::atoi(argv[++i]);
        else if (a == "--batch-size" && i + 1 < argc) batch_size = std::atoi(argv[++i]);
        else if (a == "--lr" && i + 1 < argc) lr_start = std::atof(argv[++i]);
        else if (a == "--lr-min" && i + 1 < argc) lr_end = std::atof(argv[++i]);
        else if (a == "--wdl" && i + 1 < argc) { float v = std::atof(argv[++i]); wdl_start = v; wdl_end = v; }
        else if (a == "--wdl-start" && i + 1 < argc) wdl_start = std::atof(argv[++i]);
        else if (a == "--wdl-end" && i + 1 < argc) wdl_end = std::atof(argv[++i]);
        else if (a == "--scale" && i + 1 < argc) eval_scale = std::atof(argv[++i]);
        else if (a == "--loss-power" && i + 1 < argc) loss_power = std::atof(argv[++i]);
        else if (a == "--skip-aux" && i + 1 < argc) skip_aux_weight = std::atof(argv[++i]);
    }

    std::ifstream in(data_path, std::ios::binary);
    if (!in) {
        std::cerr << "ERROR: Cannot open dataset: " << data_path << "\n";
        return 1;
    }
    V2BinHeader hdr;
    in.read(reinterpret_cast<char*>(&hdr), sizeof(hdr));
    if (std::memcmp(hdr.magic, "ANAKV2BN", 8) != 0 || hdr.rec_size != sizeof(V2Record)) {
        std::cerr << "ERROR: Invalid V2BinHeader in " << data_path << "\n";
        return 1;
    }

    std::uint64_t total_records = hdr.count;
    std::uint64_t val_records = std::min<std::uint64_t>(2000000, total_records / 50);
    std::uint64_t train_records = total_records - val_records;

    std::uint64_t extra_records = 0;
    if (!extra_data_path.empty() && extra_repeat > 0) {
        std::ifstream ex(extra_data_path, std::ios::binary);
        if (!ex) { std::cerr << "ERROR: Cannot open extra dataset: " << extra_data_path << "\n"; return 1; }
        V2BinHeader ex_hdr;
        ex.read(reinterpret_cast<char*>(&ex_hdr), sizeof(ex_hdr));
        if (std::memcmp(ex_hdr.magic, "ANAKV2BN", 8) != 0 || ex_hdr.rec_size != sizeof(V2Record)) {
            std::cerr << "ERROR: Invalid V2BinHeader in " << extra_data_path << "\n"; return 1;
        }
        extra_records = ex_hdr.count;
    }

    cudaDeviceProp prop;
    CUDA_CHECK(cudaGetDeviceProperties(&prop, 0));
    std::cout << "============================================================================\n";
    std::cout << "Anak Native CUDA Dual-Head Trainer | (16x768 -> 1024) -> [Skip + 16->32->1]x8\n";
    std::cout << "GPU: " << prop.name << " | Dataset: " << data_path << " (" << (total_records / 1000000) << "M recs)\n";
    if (extra_records > 0) std::cout << "Extra Dataset: " << extra_data_path << " (" << (extra_records / 1000000.0) << "M recs x " << extra_repeat << ")\n";
    std::cout << "Train: " << (train_records + extra_records * extra_repeat) << " | Val: " << val_records << " | Epochs: " << epochs
              << " | Batch: " << batch_size << " | LR: " << lr_start << " -> " << lr_end
              << " | WDL: " << wdl_start << " -> " << wdl_end << " | LossPower: " << loss_power << " | SkipAux: " << skip_aux_weight << "\n";
    std::cout << "============================================================================\n" << std::flush;

    ParamBuffer ft_bucket, ft_base, ft_bias, skip_w, l1_w, l1_b, l2_w, l2_b, out_w, out_b;
    ft_bucket.allocate(FEATURE_COUNT * HL, 0.0f);
    ft_base.allocate(RAW_FEATURES * HL, 0.0f);
    ft_bias.allocate(HL, 0.0f);
    skip_w.allocate(OUTPUT_BUCKETS * HL, 1.98f);
    l1_w.allocate(OUTPUT_BUCKETS * L1_DIM * HL, 1.98f);
    l1_b.allocate(OUTPUT_BUCKETS * L1_DIM, 0.0f);
    l2_w.allocate(OUTPUT_BUCKETS * L2_DIM * L1_DIM, 1.98f);
    l2_b.allocate(OUTPUT_BUCKETS * L2_DIM, 0.0f);
    out_w.allocate(OUTPUT_BUCKETS * L2_DIM, 1.98f);
    out_b.allocate(OUTPUT_BUCKETS, 0.0f);

    std::mt19937 rng(42);
    auto init_normal = [&](ParamBuffer& buf, float std_dev) {
        std::normal_distribution<float> dist(0.0f, std_dev);
        std::vector<float> h(buf.n);
        for (int i = 0; i < buf.n; ++i) h[i] = dist(rng);
        buf.upload(h);
    };
    init_normal(ft_bucket, 0.02f);
    init_normal(ft_base, 0.04f);
    ft_bias.upload(std::vector<float>(HL, 0.0f));
    init_normal(skip_w, 1.0f / std::sqrt(static_cast<float>(HL)));
    init_normal(l1_w, 1.0f / std::sqrt(static_cast<float>(HL)));
    l1_b.upload(std::vector<float>(OUTPUT_BUCKETS * L1_DIM, 0.0f));
    init_normal(l2_w, 1.0f / std::sqrt(static_cast<float>(L1_DIM)));
    l2_b.upload(std::vector<float>(OUTPUT_BUCKETS * L2_DIM, 0.0f));
    init_normal(out_w, 1.0f / std::sqrt(static_cast<float>(L2_DIM)));
    out_b.upload(std::vector<float>(OUTPUT_BUCKETS, 0.0f));

    if (!init_nnue_path.empty()) {
        if (!load_v3_nnue_into_params(init_nnue_path, ft_bucket, ft_base, ft_bias, skip_w, l1_w, l1_b, l2_w, l2_b, out_w, out_b)) {
            return 1;
        }
    }

    V2Record* d_batch = nullptr;
    float* d_acc_our = nullptr;
    float* d_acc_their = nullptr;
    float* d_p = nullptr;
    float* d_l1 = nullptr;
    float* d_l2 = nullptr;
    float* d_grad_pred = nullptr;
    float* d_grad_skip = nullptr;
    float* d_loss_sum = nullptr;
    CUDA_CHECK(cudaMalloc(&d_batch, sizeof(V2Record) * batch_size));
    CUDA_CHECK(cudaMalloc(&d_acc_our, sizeof(float) * batch_size * HL));
    CUDA_CHECK(cudaMalloc(&d_acc_their, sizeof(float) * batch_size * HL));
    CUDA_CHECK(cudaMalloc(&d_p, sizeof(float) * batch_size * HL));
    CUDA_CHECK(cudaMalloc(&d_l1, sizeof(float) * batch_size * L1_DIM));
    CUDA_CHECK(cudaMalloc(&d_l2, sizeof(float) * batch_size * L2_DIM));
    CUDA_CHECK(cudaMalloc(&d_grad_pred, sizeof(float) * batch_size));
    CUDA_CHECK(cudaMalloc(&d_grad_skip, sizeof(float) * batch_size));
    CUDA_CHECK(cudaMalloc(&d_loss_sum, sizeof(float)));

    std::vector<V2Record> val_buf(val_records);
    in.seekg(sizeof(V2BinHeader) + train_records * sizeof(V2Record), std::ios::beg);
    in.read(reinterpret_cast<char*>(val_buf.data()), val_records * sizeof(V2Record));

    constexpr std::uint64_t CHUNK_RECS = 2097152;
    V2Record* h_chunks[2];
    CUDA_CHECK(cudaMallocHost(&h_chunks[0], CHUNK_RECS * sizeof(V2Record)));
    CUDA_CHECK(cudaMallocHost(&h_chunks[1], CHUNK_RECS * sizeof(V2Record)));

    std::uint64_t steps_per_epoch = ((train_records + extra_records * extra_repeat) + batch_size - 1) / batch_size;
    std::uint64_t total_steps = steps_per_epoch * epochs;
    std::uint64_t warmup_steps = std::min<std::uint64_t>(500, total_steps / 20);
    std::uint64_t global_step = 0;

    float inv_eval_scale = 1.0f / eval_scale;
    float best_val_loss = 1e9f;

    for (int epoch = 1; epoch <= epochs; ++epoch) {
        auto t0 = std::chrono::steady_clock::now();
        float wdl_weight = (epochs <= 1) ? wdl_end
            : (wdl_start + (wdl_end - wdl_start) * (static_cast<float>(epoch - 1) / static_cast<float>(epochs - 1)));

        struct ChunkTask { bool is_extra; std::uint64_t idx; };
        std::vector<ChunkTask> tasks;
        std::uint64_t num_main_chunks = (train_records + CHUNK_RECS - 1) / CHUNK_RECS;
        for (std::uint64_t c = 0; c < num_main_chunks; ++c) tasks.push_back({false, c});
        if (extra_records > 0 && extra_repeat > 0) {
            std::uint64_t num_ex_chunks = (extra_records + CHUNK_RECS - 1) / CHUNK_RECS;
            for (int r = 0; r < extra_repeat; ++r)
                for (std::uint64_t c = 0; c < num_ex_chunks; ++c) tasks.push_back({true, c});
        }
        std::shuffle(tasks.begin(), tasks.end(), rng);
        std::uint64_t num_chunks = tasks.size();

        auto read_chunk = [&](const ChunkTask& t, V2Record* dst) -> std::uint64_t {
            const std::string& path = t.is_extra ? extra_data_path : data_path;
            std::uint64_t total = t.is_extra ? extra_records : train_records;
            std::uint64_t start = t.idx * CHUNK_RECS;
            std::uint64_t count = std::min<std::uint64_t>(CHUNK_RECS, total - start);
            std::ifstream f_local(path, std::ios::binary);
            f_local.seekg(sizeof(V2BinHeader) + start * sizeof(V2Record), std::ios::beg);
            f_local.read(reinterpret_cast<char*>(dst), count * sizeof(V2Record));
            return count;
        };

        std::uint64_t cur_count = read_chunk(tasks[0], h_chunks[0]);
        double epoch_loss_sum = 0.0;
        std::uint64_t epoch_seen = 0;

        for (std::uint64_t ci = 0; ci < num_chunks; ++ci) {
            int cur_buf = ci & 1;
            int next_buf = cur_buf ^ 1;
            std::uint64_t next_count = 0;
            std::thread reader_thread;
            if (ci + 1 < num_chunks) {
                reader_thread = std::thread([&]() {
                    next_count = read_chunk(tasks[ci + 1], h_chunks[next_buf]);
                });
            }

            V2Record* chunk_ptr = h_chunks[cur_buf];
            for (std::uint64_t off = 0; off < cur_count; off += batch_size) {
                int bs = static_cast<int>(std::min<std::uint64_t>(batch_size, cur_count - off));
                CUDA_CHECK(cudaMemcpy(d_batch, chunk_ptr + off, bs * sizeof(V2Record), cudaMemcpyHostToDevice));
                CUDA_CHECK(cudaMemset(d_loss_sum, 0, sizeof(float)));

                forward_v3_kernel<256><<<bs, 256>>>(
                    d_batch, bs,
                    ft_bucket.d_param, ft_base.d_param, ft_bias.d_param,
                    skip_w.d_param, l1_w.d_param, l1_b.d_param, l2_w.d_param, l2_b.d_param, out_w.d_param, out_b.d_param,
                    d_acc_our, d_acc_their, d_p, d_l1, d_l2, d_grad_pred, d_grad_skip, d_loss_sum,
                    wdl_weight, inv_eval_scale, loss_power, skip_aux_weight, true
                );

                backward_v3_kernel<256><<<bs, 256>>>(
                    d_batch, bs,
                    skip_w.d_param, l1_w.d_param, l2_w.d_param, out_w.d_param,
                    d_acc_our, d_acc_their, d_p, d_l1, d_l2, d_grad_pred, d_grad_skip,
                    ft_bucket.d_grad, ft_base.d_grad, ft_bias.d_grad,
                    skip_w.d_grad, l1_w.d_grad, l1_b.d_grad, l2_w.d_grad, l2_b.d_grad, out_w.d_grad, out_b.d_grad
                );

                global_step++;
                float lr;
                if (global_step <= warmup_steps) {
                    lr = lr_start * (0.1f + 0.9f * (static_cast<float>(global_step) / std::max<std::uint64_t>(1, warmup_steps)));
                } else {
                    double prog = static_cast<double>(global_step - warmup_steps) / std::max<std::uint64_t>(1, total_steps - warmup_steps);
                    prog = std::clamp(prog, 0.0, 1.0);
                    double cos_f = 0.5 * (1.0 + std::cos(3.14159265358979323846 * prog));
                    lr = static_cast<float>(lr_end + (lr_start - lr_end) * cos_f);
                }

                float inv_bc1 = 1.0f / (1.0f - std::pow(0.9f, static_cast<float>(global_step)));
                float inv_bc2 = 1.0f / (1.0f - std::pow(0.999f, static_cast<float>(global_step)));
                float ema_d = std::min(0.999f, (1.0f + global_step) / (10.0f + global_step));

                ft_bucket.step(lr, inv_bc1, inv_bc2, ema_d);
                ft_base.step(lr, inv_bc1, inv_bc2, ema_d);
                ft_bias.step(lr, inv_bc1, inv_bc2, ema_d);
                skip_w.step(lr, inv_bc1, inv_bc2, ema_d);
                l1_w.step(lr, inv_bc1, inv_bc2, ema_d);
                l1_b.step(lr, inv_bc1, inv_bc2, ema_d);
                l2_w.step(lr, inv_bc1, inv_bc2, ema_d);
                l2_b.step(lr, inv_bc1, inv_bc2, ema_d);
                out_w.step(lr, inv_bc1, inv_bc2, ema_d);
                out_b.step(lr, inv_bc1, inv_bc2, ema_d);

                float h_loss = 0.0f;
                CUDA_CHECK(cudaMemcpy(&h_loss, d_loss_sum, sizeof(float), cudaMemcpyDeviceToHost));
                epoch_loss_sum += h_loss;
                epoch_seen += bs;
            }

            if (reader_thread.joinable()) reader_thread.join();
            cur_count = next_count;
        }

        double val_loss_sum = 0.0;
        for (std::uint64_t off = 0; off < val_records; off += batch_size) {
            int bs = static_cast<int>(std::min<std::uint64_t>(batch_size, val_records - off));
            CUDA_CHECK(cudaMemcpy(d_batch, val_buf.data() + off, bs * sizeof(V2Record), cudaMemcpyHostToDevice));
            CUDA_CHECK(cudaMemset(d_loss_sum, 0, sizeof(float)));
            forward_v3_kernel<256><<<bs, 256>>>(
                d_batch, bs,
                ft_bucket.d_ema, ft_base.d_ema, ft_bias.d_ema,
                skip_w.d_ema, l1_w.d_ema, l1_b.d_ema, l2_w.d_ema, l2_b.d_ema, out_w.d_ema, out_b.d_ema,
                d_acc_our, d_acc_their, d_p, d_l1, d_l2, d_grad_pred, d_grad_skip, d_loss_sum,
                wdl_end, inv_eval_scale, loss_power, 0.0f, false
            );
            float h_vloss = 0.0f;
            CUDA_CHECK(cudaMemcpy(&h_vloss, d_loss_sum, sizeof(float), cudaMemcpyDeviceToHost));
            val_loss_sum += h_vloss;
        }

        double dt = std::max(0.001, std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count());
        float avg_train = static_cast<float>(epoch_loss_sum / epoch_seen);
        float avg_val = static_cast<float>(val_loss_sum / val_records);

        std::cout << "Epoch " << std::setw(2) << epoch << "/" << epochs
                  << " | Train Loss: " << std::fixed << std::setprecision(6) << avg_train
                  << " | EMA Val Loss: " << avg_val
                  << " | " << std::setprecision(2) << (double(epoch_seen) / dt / 1e6) << "M pos/s ("
                  << std::setprecision(1) << dt << "s)\n" << std::flush;

        if (avg_val < best_val_loss) {
            best_val_loss = avg_val;
            export_v3_nnue(out_path, ft_bucket, ft_base, ft_bias, skip_w, l1_w, l1_b, l2_w, l2_b, out_w, out_b);
        }
    }

    CUDA_CHECK(cudaFreeHost(h_chunks[0]));
    CUDA_CHECK(cudaFreeHost(h_chunks[1]));
    cudaFree(d_batch);
    cudaFree(d_acc_our);
    cudaFree(d_acc_their);
    cudaFree(d_p);
    cudaFree(d_l1);
    cudaFree(d_l2);
    cudaFree(d_grad_pred);
    cudaFree(d_grad_skip);
    cudaFree(d_loss_sum);
    ft_bucket.free_all();
    ft_base.free_all();
    ft_bias.free_all();
    skip_w.free_all();
    l1_w.free_all();
    l1_b.free_all();
    l2_w.free_all();
    l2_b.free_all();
    out_w.free_all();
    out_b.free_all();

    std::cout << "Training complete! Best EMA Val Loss: " << std::fixed << std::setprecision(6) << best_val_loss << "\n";
    return 0;
}
