using System.Runtime.Intrinsics.X86;
using Anak.Data.Nnue;
using Anak.Data.Nnue.Kernels;
using Xunit;

namespace Anak.Tests.Data;

public sealed unsafe class NnueKernelParityTests
{
    private static List<NnueKernelBase> GetSupportedSimdKernels()
    {
        List<NnueKernelBase> kernels = [];
        if (Avx2.IsSupported) kernels.Add(new Avx2NnueKernel());
        if (Avx512BW.IsSupported) kernels.Add(new Avx512NnueKernel());
        return kernels;
    }

    [Theory]
    [InlineData(64)]
    [InlineData(256)]
    [InlineData(512)]
    [InlineData(1024)]
    [InlineData(1536)]
    [InlineData(131)] // non-power-of-two tail coverage
    public void AccumulatorOps_MatchGenericBitExactly(int dim)
    {
        GenericNnueKernel generic = new();
        Random rng = new(42 + dim);

        short[] baseAcc = new short[dim];
        short[] w1 = new short[dim];
        short[] w2 = new short[dim];
        short[] w3 = new short[dim];
        short[] w4 = new short[dim];
        for (int i = 0; i < dim; i++)
        {
            baseAcc[i] = (short)rng.Next(-500, 500);
            w1[i] = (short)rng.Next(-200, 200);
            w2[i] = (short)rng.Next(-200, 200);
            w3[i] = (short)rng.Next(-200, 200);
            w4[i] = (short)rng.Next(-200, 200);
        }

        short** added = stackalloc short*[2];
        short** removed = stackalloc short*[2];

        foreach (NnueKernelBase simd in GetSupportedSimdKernels())
        {
            // AddFeature16
            short[] gAcc = (short[])baseAcc.Clone();
            short[] sAcc = (short[])baseAcc.Clone();
            fixed (short* pW1 = w1, pW2 = w2, pW3 = w3, pW4 = w4, pBase = baseAcc, pG = gAcc, pS = sAcc)
            {
                generic.AddFeature16(pW1, pG, dim);
                simd.AddFeature16(pW1, pS, dim);
                Assert.Equal(gAcc, sAcc);

                // SubAddFeature16
                generic.SubAddFeature16(pW1, pW2, pBase, pG, dim);
                simd.SubAddFeature16(pW1, pW2, pBase, pS, dim);
                Assert.Equal(gAcc, sAcc);

                // SubSubAddFeature16
                generic.SubSubAddFeature16(pW1, pW2, pW3, pBase, pG, dim);
                simd.SubSubAddFeature16(pW1, pW2, pW3, pBase, pS, dim);
                Assert.Equal(gAcc, sAcc);

                // SubSubAddAddFeature16
                generic.SubSubAddAddFeature16(pW1, pW2, pW3, pW4, pBase, pG, dim);
                simd.SubSubAddAddFeature16(pW1, pW2, pW3, pW4, pBase, pS, dim);
                Assert.Equal(gAcc, sAcc);

                // CopyAcc
                generic.CopyAcc(pBase, pG, dim);
                simd.CopyAcc(pBase, pS, dim);
                Assert.Equal(gAcc, sAcc);
            }

            // ApplyDiffAndDualStore
            short[] gCache = (short[])baseAcc.Clone();
            short[] sCache = (short[])baseAcc.Clone();
            short[] gDst = new short[dim];
            short[] sDst = new short[dim];
            fixed (short* pW1 = w1, pW2 = w2, pW3 = w3, pW4 = w4, pBase = baseAcc, pGC = gCache, pSC = sCache, pGD = gDst, pSD = sDst)
            {
                added[0] = pW1;
                added[1] = pW2;
                removed[0] = pW3;
                removed[1] = pW4;

                generic.ApplyDiffAndDualStore(pGC, pGD, added, 2, removed, 2, dim);
                simd.ApplyDiffAndDualStore(pSC, pSD, added, 2, removed, 2, dim);
                Assert.Equal(gCache, sCache);
                Assert.Equal(gDst, sDst);

                // AccumulateFeatures16
                generic.AccumulateFeatures16(pBase, pGD, added, 2, dim);
                simd.AccumulateFeatures16(pBase, pSD, added, 2, dim);
                Assert.Equal(gDst, sDst);
            }
        }
    }

    [Theory]
    [InlineData(256)]
    [InlineData(512)]
    [InlineData(1024)]
    [InlineData(1536)]
    public void DotV2Kernels_MatchGenericBitExactly(int dim)
    {
        GenericNnueKernel generic = new();
        Random rng = new(1337 + dim);
        int halfDim = dim >> 1;

        short[] ourAcc = new short[dim];
        short[] theirAcc = new short[dim];
        short[] outW = new short[dim * 2];
        for (int i = 0; i < dim; i++)
        {
            ourAcc[i] = (short)rng.Next(-100, 400);
            theirAcc[i] = (short)rng.Next(-100, 400);
        }
        for (int i = 0; i < outW.Length; i++)
        {
            outW[i] = (short)rng.Next(-64, 64);
        }

        foreach (NnueKernelBase simd in GetSupportedSimdKernels())
        {
            fixed (short* pOur = ourAcc, pTheir = theirAcc, pW = outW)
            {
                long gPair = generic.DotPairwiseDualV2(pOur, pTheir, pW, halfDim);
                long sPair = simd.DotPairwiseDualV2(pOur, pTheir, pW, halfDim);
                Assert.Equal(gPair, sPair);

                long gScrelu = generic.DotScreluV2(pOur, pW, dim);
                long sScrelu = simd.DotScreluV2(pOur, pW, dim);
                Assert.Equal(gScrelu, sScrelu);
            }
        }
    }

    [Fact]
    public void DualHeadKernels_MatchGenericBitExactly()
    {
        const int dim = 1024;
        const int halfDim = dim >> 1;
        GenericNnueKernel generic = new();
        Random rng = new(2027);

        short[] ourAcc = new short[dim];
        short[] theirAcc = new short[dim];
        sbyte[] skipW = new sbyte[dim];
        sbyte[] l1W = new sbyte[(dim >> 2) * 64];
        int[] l1B = new int[NnueConstants.DualHeadL1Dim];
        sbyte[] l2W = new sbyte[NnueConstants.DualHeadL2Dim * NnueConstants.DualHeadL1Dim];
        int[] l2B = new int[NnueConstants.DualHeadL2Dim];
        sbyte[] outW = new sbyte[NnueConstants.DualHeadL2Dim];

        for (int i = 0; i < dim; i++)
        {
            // Include plenty of negative values to exercise NNZ sparsity masks
            ourAcc[i] = (short)rng.Next(-200, 300);
            theirAcc[i] = (short)rng.Next(-200, 300);
            skipW[i] = (sbyte)rng.Next(-64, 64);
        }
        for (int i = 0; i < l1W.Length; i++) l1W[i] = (sbyte)rng.Next(-64, 64);
        for (int i = 0; i < l1B.Length; i++) l1B[i] = rng.Next(-500, 500);
        for (int i = 0; i < l2W.Length; i++) l2W[i] = (sbyte)rng.Next(-64, 64);
        for (int i = 0; i < l2B.Length; i++) l2B[i] = rng.Next(-500, 500);
        for (int i = 0; i < outW.Length; i++) outW[i] = (sbyte)rng.Next(-64, 64);

        byte[] gP = new byte[dim];
        ushort[] gMasks = new ushort[dim >> 6];
        byte[] gL1 = new byte[NnueConstants.DualHeadL1Dim];
        byte[] gL2 = new byte[NnueConstants.DualHeadL2Dim];
        int gSkip, gOut;

        fixed (short* pOur = ourAcc, pTheir = theirAcc)
        fixed (sbyte* pSkipW = skipW, pL1W = l1W, pL2W = l2W, pOutW = outW)
        fixed (int* pL1B = l1B, pL2B = l2B)
        fixed (byte* pGP = gP, pGL1 = gL1, pGL2 = gL2)
        fixed (ushort* pGM = gMasks)
        {
            gSkip = generic.ComputePairwiseAndSkip(pOur, pTheir, halfDim, pSkipW, pGP, pGM);
            generic.ComputeDualHeadL1(pGP, dim, pGM, pL1W, pL1B, pGL1);
            generic.ComputeDualHeadL2(pGL1, pL2W, pL2B, pGL2);
            gOut = generic.ComputeDualHeadOut(pGL2, pOutW);

            foreach (NnueKernelBase simd in GetSupportedSimdKernels())
            {
                sbyte[] sSkipW = (sbyte[])skipW.Clone();
                sbyte[] sL1W = (sbyte[])l1W.Clone();
                byte[] sP = new byte[dim];
                ushort[] sMasks = new ushort[dim >> 6];
                byte[] sL1 = new byte[NnueConstants.DualHeadL1Dim];
                byte[] sL2 = new byte[NnueConstants.DualHeadL2Dim];

                fixed (sbyte* pSSkipW = sSkipW, pSL1W = sL1W)
                fixed (byte* pSP = sP, pSL1 = sL1, pSL2 = sL2)
                fixed (ushort* pSM = sMasks)
                {
                    NnueWeights.DualHeadBucket bucket = new()
                    {
                        SkipWeights = pSSkipW,
                        L1Weights = pSL1W,
                        L1Biases = pL1B,
                        L2Weights = pL2W,
                        L2Biases = pL2B,
                        MlpOutWeights = pOutW,
                    };
                    simd.PrepareDualHeadBucket(ref bucket, dim);

                    int sSkip = simd.ComputePairwiseAndSkip(pOur, pTheir, halfDim, pSSkipW, pSP, pSM);
                    Assert.Equal(gSkip, sSkip);

                    simd.ComputeDualHeadL1(pSP, dim, pSM, pSL1W, pL1B, pSL1);
                    Assert.Equal(gL1, sL1);

                    simd.ComputeDualHeadL2(pSL1, pL2W, pL2B, pSL2);
                    Assert.Equal(gL2, sL2);

                    int sOut = simd.ComputeDualHeadOut(pSL2, pOutW);
                    Assert.Equal(gOut, sOut);
                }
            }
        }
    }
}
