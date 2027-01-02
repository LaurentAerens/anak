using System.Runtime.CompilerServices;

namespace Anak.Data.Nnue.Kernels;

/// <summary>
/// Sealed generic NNUE kernel (Vector128 + scalar only, zero AVX instructions).
/// Used for generic x86-64-v2 and ARM64 builds.
/// </summary>
[SkipLocalsInit]
internal sealed class GenericNnueKernel : NnueKernelBase
{
}
