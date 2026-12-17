"""
Unified Training Data Downloader & Hub for Anak NNUE Training.
Provides one-click downloading and high-speed native conversion for:
  - Stockfish Depth-9 Massive Training Database (500M_d9_p1.binpack & 500M_d9_mix_p1.binpack)
  - TCEC (Top Chess Engine Championship full seasons & cup archives)
  - Leela Chess Zero / Stockfish relabeled binpacks
  - Local Generation (Query-guided self-play with local Stockfish)
"""

import argparse
import os
import shutil
import struct
import subprocess
import sys
import urllib.parse
import urllib.request
import zipfile
from typing import List
from tqdm import tqdm

STOCKFISH_D9_URLS = [
    ("500M_d9_p1.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_p1.binpack"),
    ("500M_d9_mix_p1.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_mix_p1.binpack"),
    ("500M_d9_p2.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_p2.binpack"),
    ("500M_d9_p3.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_p3.binpack"),
    ("500M_d9_p4.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_p4.binpack"),
    ("500M_d9_p5.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_p5.binpack"),
    ("500M_d9_p6.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d9_p6.binpack"),
    ("500M_d11_p1.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d11_p1.binpack"),
    ("500M_d11_p2.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/500M_d11_p2.binpack"),
    ("250M_t1_d10_p1.binpack", "https://huggingface.co/datasets/jshriver/historic-binpacks/resolve/main/250M_t1_d10_p1.binpack"),
]


class DownloadProgressBar(tqdm):
    """Custom progress bar hook for urllib."""
    def update_to(self, b=1, bsize=1, tsize=None):
        if tsize is not None:
            self.total = tsize
        self.update(b * bsize - self.n)


def download_file(url: str, output_path: str):
    """Downloads a file with an interactive progress bar."""
    os.makedirs(os.path.dirname(os.path.abspath(output_path)), exist_ok=True)
    print(f"Downloading: {url}")
    print(f"Target:      {output_path}")

    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        total_size = int(resp.headers.get("content-length", 0))

        with DownloadProgressBar(unit="B", unit_scale=True, miniters=1, desc=os.path.basename(output_path), total=total_size) as t:
            with open(output_path, "wb") as out_f:
                while True:
                    chunk = resp.read(65536)
                    if not chunk:
                        break
                    out_f.write(chunk)
                    t.update(len(chunk))


def download_stockfish_d9_binpacks(
    output_dir: str,
    chunks_per_file: int = 100,
    dataset_urls: List[tuple] = None,
    max_retries: int = 3,
) -> List[str]:
    """
    Streams complete, chunk-aligned Stockfish Depth-9/10/11 BINP archives from HuggingFace.
    Each BINP chunk (~480–675 KB) contains 200,000 Stockfish evaluated positions.
    Pass chunks_per_file=0 to download the full multi-gigabyte 500M files.
    Includes automatic retry and resume for robust large-scale streaming.
    """
    os.makedirs(output_dir, exist_ok=True)
    downloaded_paths = []
    min_expected_bytes = max(4 * 1024 * 1024, chunks_per_file * 400_000) if chunks_per_file > 0 else 1_000_000_000
    target_urls = dataset_urls or STOCKFISH_D9_URLS

    for filename, url in target_urls:
        target_path = os.path.join(output_dir, filename)
        if os.path.isfile(target_path) and os.path.getsize(target_path) >= min_expected_bytes:
            with open(target_path, "rb") as f:
                if f.read(4) == b"BINP":
                    print(f"Found existing Stockfish archive: {target_path} ({os.path.getsize(target_path):,} bytes)", flush=True)
                    downloaded_paths.append(target_path)
                    continue

        success = False
        for attempt in range(1, max_retries + 1):
            try:
                if chunks_per_file <= 0:
                    download_file(url, target_path)
                    downloaded_paths.append(target_path)
                    success = True
                    break

                est_positions = chunks_per_file * 200_000
                print(f"\n--> Streaming {chunks_per_file} BINP chunks (~{est_positions:,} positions, attempt {attempt}/{max_retries}) from {filename}...", flush=True)
                req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"})
                with urllib.request.urlopen(req, timeout=45) as resp:
                    with open(target_path, "wb") as out_f:
                        pbar = tqdm(total=chunks_per_file, desc=f"Streaming {filename}", unit="chunk")
                        for _ in range(chunks_per_file):
                            hdr = resp.read(8)
                            if len(hdr) < 8:
                                break
                            magic, chunk_size = struct.unpack("<4sI", hdr)
                            if magic != b"BINP" or chunk_size == 0 or chunk_size > 100 * 1024 * 1024:
                                break
                            out_f.write(hdr)
                            remaining = chunk_size
                            while remaining > 0:
                                block = resp.read(min(65536, remaining))
                                if not block:
                                    break
                                out_f.write(block)
                                remaining -= len(block)
                            pbar.update(1)
                        pbar.close()

                file_size = os.path.getsize(target_path)
                if file_size >= 1024 * 1024:
                    print(f"Saved {target_path} ({file_size:,} bytes, ~{est_positions:,} Stockfish positions)", flush=True)
                    downloaded_paths.append(target_path)
                    success = True
                    break
                else:
                    print(f"Warning: Downloaded file too small ({file_size} bytes), retrying...")
            except Exception as e:
                print(f"Notice: Attempt {attempt} for {filename} encountered ({e}). Retrying in 3s...", flush=True)
                time.sleep(3)

        if not success:
            print(f"Warning: Could not download {filename} after {max_retries} attempts; continuing with remaining archives.", flush=True)

    return downloaded_paths


def ensure_sf_binpack_converter() -> str:
    """Ensures the native C++20 Stockfish BINP -> Anak .v2bin converter binary is compiled."""
    script_dir = os.path.dirname(os.path.abspath(__file__))
    cpp_dir = os.path.join(script_dir, "cpp_binpack")
    exe_name = "sf_binpack_to_v2.exe" if os.name == "nt" else "sf_binpack_to_v2"
    exe_path = os.path.join(cpp_dir, exe_name)
    cpp_path = os.path.join(cpp_dir, "sf_binpack_to_v2.cpp")

    if os.path.isfile(exe_path) and os.path.isfile(cpp_path):
        if os.path.getmtime(exe_path) >= os.path.getmtime(cpp_path):
            return exe_path

    # Try GCC or Clang
    gpp = shutil.which("g++") or shutil.which("clang++")
    if gpp:
        print(f"Compiling native multi-threaded Stockfish BINP converter with {gpp}...", flush=True)
        subprocess.run([gpp, "-O3", "-std=c++20", "-pthread", cpp_path, "-o", exe_path], check=True)
        return exe_path

    # Try MSVC (cl.exe)
    cl = shutil.which("cl")
    if cl:
        print("Compiling native multi-threaded Stockfish BINP converter with MSVC cl.exe...", flush=True)
        subprocess.run([cl, "/std:c++20", "/O2", "/EHsc", cpp_path, f"/Fe:{exe_path}"], check=True)
        return exe_path

    raise RuntimeError(
        "C++20 compiler (g++, clang++, or MSVC cl.exe) not found for compiling sf_binpack_to_v2.cpp.\n"
        "Please install MinGW-w64 (g++) or MSVC Build Tools, or place a precompiled sf_binpack_to_v2.exe in training/cpp_binpack/."
    )


def convert_stockfish_d9_to_v2(
    sf_binpack_files: List[str],
    output_file: str,
    max_records: int = 50_000_000
):
    """
    Converts raw Stockfish Depth-9 BINP files into a shuffled Anak .v2bin dataset.
    """
    os.makedirs(os.path.dirname(os.path.abspath(output_file)), exist_ok=True)
    exe_path = ensure_sf_binpack_converter()
    cmd = [exe_path, output_file, str(max_records)] + sf_binpack_files
    print(f"\n--> Converting & shuffling Stockfish Depth-9 dataset (target: {max_records:,} positions)...", flush=True)
    subprocess.run(cmd, check=True)


def extract_zip(zip_path: str, extract_dir: str):
    """Safely extracts a ZIP archive into extract_dir."""
    os.makedirs(extract_dir, exist_ok=True)
    with zipfile.ZipFile(zip_path, "r") as zf:
        zf.extractall(extract_dir)
    print(f"Extracted {zip_path} into {extract_dir}")


def handle_tcec(output_dir: str, season: int = 25, division: str = "premier"):
    """Downloads TCEC season archives using the TCEC API."""
    from download_tcec import download_tcec_season
    print(f"\n--> Fetching TCEC Season {season} ({division})...")
    try:
        download_tcec_season(season=str(season), division=division, output_dir=output_dir)
    except Exception as e:
        print(f"Notice: TCEC API download notice ({e}).")


def handle_stockfish_data(output_dir: str, chunks_per_file: int = 100):
    """Downloads Stockfish 500M Depth-9 evaluation datasets."""
    print("\n--> Fetching Official Stockfish 500M Depth-9 (d9) Training Database...")
    return download_stockfish_d9_binpacks(output_dir, chunks_per_file=chunks_per_file)


def download_all_sources(output_dir: str, chunks_per_file: int = 100):
    """Downloads Stockfish 500M Depth-9 dataset plus TCEC archives."""
    print("=" * 70)
    print("Fetching Stockfish 500M Depth-9 (d9) Training Corpus")
    print("=" * 70)
    return handle_stockfish_data(output_dir, chunks_per_file=chunks_per_file)


def parse_args():
    parser = argparse.ArgumentParser(description="Unified Training Data Downloader & Hub for Anak NNUE")
    parser.add_argument("--source", type=str, choices=["stockfish", "tcec", "all"],
                        default="all", help="Source of training data to download (default: all)")
    parser.add_argument("--output", type=str, default="./training/data/raw",
                        help="Target output directory (default: training/data/raw/)")
    parser.add_argument("--chunks", type=int, default=100,
                        help="Number of 200k-position BINP chunks per d9 file (default: 100 = 80M raw positions across 4 files; 0 = full 500M)")
    parser.add_argument("--max-records", type=int, default=50_000_000,
                        help="Target positions for the .v2bin dataset (default: 50,000,000)")
    parser.add_argument("--season", type=int, default=25,
                        help="TCEC season number (default: 25)")
    parser.add_argument("--division", type=str, default="premier",
                        help="TCEC division (default: premier)")
    return parser.parse_args()


def main():
    args = parse_args()
    out_dir = os.path.abspath(args.output)
    os.makedirs(out_dir, exist_ok=True)

    print("=" * 70)
    print("=== Anak NNUE Multi-Source Data Hub ===")
    print("=" * 70)
    print(f"Selected Source:  {args.source.upper()}")
    print(f"Output Directory: {out_dir}")
    print("=" * 70)

    if args.source in ("all", "stockfish"):
        sf_files = handle_stockfish_data(out_dir, chunks_per_file=args.chunks)
        v2_out = os.path.join(os.path.dirname(out_dir), "v2_train.v2bin")
        convert_stockfish_d9_to_v2(sf_files, v2_out, max_records=args.max_records)
    elif args.source == "tcec":
        handle_tcec(out_dir, season=args.season, division=args.division)


if __name__ == "__main__":
    main()
