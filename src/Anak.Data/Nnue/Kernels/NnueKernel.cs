#if !SIMD_AVX512 && !SIMD_AVX2 && !SIMD_GENERIC
using System.Runtime.Intrinsics.X86;
#endif

namespace Anak.Data.Nnue.Kernels;

/// <summary>
/// Compile-time selected NNUE SIMD kernel.
/// In NativeAOT publish builds (SIMD_AVX512 / SIMD_AVX2 / SIMD_GENERIC), <see cref="Current"/>
/// is statically typed to the concrete kernel class so NativeAOT devirtualizes and inlines all
/// hot calls while trimming unused ISA implementations from the binary.
/// In local dev / test builds (no SIMD_* constant), <see cref="Current"/> selects the best ISA at startup.
/// </summary>
internal static class NnueKernel
{
#if SIMD_AVX512
    public static readonly Avx512NnueKernel Current = new();
#elif SIMD_AVX2
    public static readonly Avx2NnueKernel Current = new();
#elif SIMD_GENERIC
    public static readonly GenericNnueKernel Current = new();
#else
    public static readonly NnueKernelBase Current =
        Avx512BW.IsSupported ? new Avx512NnueKernel()
        : Avx2.IsSupported ? new Avx2NnueKernel()
        : new GenericNnueKernel();
#endif
}
