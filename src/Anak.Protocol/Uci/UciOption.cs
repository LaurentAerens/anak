using Anak.Search;

namespace Anak.Protocol.Uci;

public enum UciOptionType
{
    Check,
    Spin,
    Combo,
    Button,
    String
}

public abstract class UciOption
{
    public string Name { get; }
    public UciOptionType Type { get; }

    protected UciOption(string name, UciOptionType type)
    {
        Name = name;
        Type = type;
    }

    public abstract string GetUciDeclaration();
    public abstract bool TrySetValue(string? value);
}

public sealed class SpinOption : UciOption
{
    private int _value;

    public int MinValue { get; }
    public int MaxValue { get; }
    public int DefaultValue { get; }

    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, MinValue, MaxValue);
            if (_value != clamped)
            {
                _value = clamped;
                ValueChanged?.Invoke(_value);
            }
        }
    }

    public event Action<int>? ValueChanged;

    public SpinOption(string name, int defaultValue, int min, int max, Action<int>? onChange = null)
        : base(name, UciOptionType.Spin)
    {
        MinValue = min;
        MaxValue = max;
        DefaultValue = Math.Clamp(defaultValue, min, max);
        _value = DefaultValue;
        if (onChange != null)
        {
            ValueChanged += onChange;
        }
    }

    public override string GetUciDeclaration() =>
        $"option name {Name} type spin default {DefaultValue} min {MinValue} max {MaxValue}";

    public override bool TrySetValue(string? value)
    {
        if (int.TryParse(value, out var parsed))
        {
            Value = parsed;
            return true;
        }
        return false;
    }
}

public sealed class CheckOption : UciOption
{
    private bool _value;

    public bool DefaultValue { get; }

    public bool Value
    {
        get => _value;
        set
        {
            if (_value != value)
            {
                _value = value;
                ValueChanged?.Invoke(_value);
            }
        }
    }

    public event Action<bool>? ValueChanged;

    public CheckOption(string name, bool defaultValue, Action<bool>? onChange = null)
        : base(name, UciOptionType.Check)
    {
        DefaultValue = defaultValue;
        _value = defaultValue;
        if (onChange != null)
        {
            ValueChanged += onChange;
        }
    }

    public override string GetUciDeclaration() =>
        $"option name {Name} type check default {(DefaultValue ? "true" : "false")}";

    public override bool TrySetValue(string? value)
    {
        if (bool.TryParse(value, out var parsed))
        {
            Value = parsed;
            return true;
        }
        if (string.Equals(value, "1", StringComparison.OrdinalIgnoreCase))
        {
            Value = true;
            return true;
        }
        if (string.Equals(value, "0", StringComparison.OrdinalIgnoreCase))
        {
            Value = false;
            return true;
        }
        return false;
    }
}

public sealed class StringOption : UciOption
{
    private string _value;

    public string DefaultValue { get; }

    public string Value
    {
        get => _value;
        set
        {
            var newVal = value ?? string.Empty;
            if (_value != newVal)
            {
                _value = newVal;
                ValueChanged?.Invoke(_value);
            }
        }
    }

    public event Action<string>? ValueChanged;

    public StringOption(string name, string defaultValue, Action<string>? onChange = null)
        : base(name, UciOptionType.String)
    {
        DefaultValue = defaultValue ?? string.Empty;
        _value = DefaultValue;
        if (onChange != null)
        {
            ValueChanged += onChange;
        }
    }

    public override string GetUciDeclaration()
    {
        var defaultStr = string.IsNullOrEmpty(DefaultValue) ? "<empty>" : DefaultValue;
        return $"option name {Name} type string default {defaultStr}";
    }

    public override bool TrySetValue(string? value)
    {
        Value = (value == "<empty>" || value == null) ? string.Empty : value;
        return true;
    }
}

public sealed class ComboOption : UciOption
{
    private string _value;

    public string DefaultValue { get; }
    public IReadOnlyList<string> VarOptions { get; }

    public string Value
    {
        get => _value;
        set
        {
            if (VarOptions.Contains(value, StringComparer.OrdinalIgnoreCase) && _value != value)
            {
                _value = value;
                ValueChanged?.Invoke(_value);
            }
        }
    }

    public event Action<string>? ValueChanged;

    public ComboOption(string name, string defaultValue, string[] varOptions, Action<string>? onChange = null)
        : base(name, UciOptionType.Combo)
    {
        VarOptions = varOptions;
        DefaultValue = defaultValue;
        _value = defaultValue;
        if (onChange != null)
        {
            ValueChanged += onChange;
        }
    }

    public override string GetUciDeclaration()
    {
        var vars = string.Join(" ", VarOptions.Select(v => $"var {v}"));
        return $"option name {Name} type combo default {DefaultValue} {vars}";
    }

    public override bool TrySetValue(string? value)
    {
        if (value != null && VarOptions.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            Value = value;
            return true;
        }
        return false;
    }
}

public sealed class UciOptionRegistry
{
    private readonly Dictionary<string, UciOption> _options = new(StringComparer.OrdinalIgnoreCase);

    public SpinOption Hash { get; }
    public SpinOption Threads { get; }
    public CheckOption OwnBook { get; }
    public StringOption BookFile { get; }
    public ComboOption BookMode { get; }
    public StringOption SyzygyPath { get; }
    public SpinOption SyzygyProbeDepth { get; }
    public CheckOption UseNnue { get; }
    public StringOption NnuePath { get; }
    public SpinOption MlpThreshold { get; }
    public StringOption SearchTraceFile { get; }
    public SpinOption LmrBase { get; }
    public SpinOption LmrDivision { get; }
    public SpinOption RfpMargin { get; }
    public SpinOption NmpBase { get; }
    public SpinOption AspirationDelta { get; }
    public SpinOption HistoryThreshold { get; }
    public SpinOption ScoreDropThreshold { get; }
    public SpinOption RfpImprovingMultiplier { get; }
    public SpinOption SingularMargin { get; }
    public SpinOption QsDeltaMargin { get; }
    public SpinOption QsSeeHistDiv { get; }
    public SpinOption HistoryBonusSlope { get; }
    public SpinOption HistoryBonusOffset { get; }
    public SpinOption HistoryMaxBonus { get; }
    public SpinOption HistoryMaxMalus { get; }
    public SpinOption HighMarginHistoryThreshold { get; }
    public SpinOption FailLowParentBonusPct { get; }
    public SpinOption CorrHistDivisor { get; }
    public SpinOption CorrHistMax { get; }
    public SpinOption FutilityMarginD1D2 { get; }
    public SpinOption FutilityMarginD3 { get; }
    public SpinOption ExtFutilityBase { get; }
    public SpinOption ExtFutilityMargin { get; }
    public SpinOption LmpBase { get; }
    public SpinOption LmpMultiplier { get; }
    public SpinOption SeeCaptureMargin { get; }
    public SpinOption SeeQuietMargin { get; }
    public SpinOption RazorMargin { get; }
    public SpinOption ProbCutMargin { get; }
    public SpinOption IirMinDepth { get; }
    public SpinOption IirDepthDiff { get; }
    public SpinOption LmrPv { get; }
    public SpinOption LmrImproving { get; }
    public SpinOption LmrCutNode { get; }
    public SpinOption LmrTtCapture { get; }
    public SpinOption LmrCounterMove { get; }
    public SpinOption LmrKingRing { get; }
    public SpinOption LmrOpponentWorsening { get; }
    public SpinOption LmrStatDiv { get; }
    public SpinOption MoveOverhead { get; }
    public SpinOption TimeMovesToGo { get; }
    public SpinOption TimeIncFactor { get; }
    public SpinOption TimeHardMultiplier { get; }
    public SpinOption TimeSoftHardRatio { get; }
    public SpinOption TimeFlipScale { get; }
    public SpinOption TimeStableScale { get; }
    public SpinOption TimeScoreDropScale { get; }
    public SpinOption TimeFailLowScale { get; }
    public ComboOption TimeNetMode { get; }
    public StringOption TimeNetFile { get; }
    public SpinOption TimeNetFastPathMs { get; }
    public SpinOption SoftScaleClampMin { get; }
    public SpinOption SoftScaleClampMax { get; }
    public SpinOption HardHeadroomMin { get; }
    public SpinOption HardHeadroomMax { get; }
    public SpinOption TimeNetStabilityScale { get; }
    public SpinOption TimeNetFlipScale { get; }
    public SpinOption TimeNetScoreDropScale { get; }
    public SpinOption TimeNetNodeFracWeight { get; }
    public CheckOption TimeNetRelaxEarlyCheck { get; }
    public CheckOption TimeNetSmartIterStop { get; }
    public CheckOption TimeNetAspirationPrior { get; }
    public CheckOption TimeNetHorizonPruning { get; }
#if TIME_TELEMETRY
    public StringOption TimeTelemetryPath { get; }
    public SpinOption TimeTelemetryJitterPct { get; }
#endif

    public UciOptionRegistry()
    {
        SearchTraceFile = new StringOption("SearchTraceFile", defaultValue: string.Empty);
        Hash = new SpinOption("Hash", defaultValue: 64, min: 1, max: 4194304);
        Threads = new SpinOption("Threads", defaultValue: 1, min: 1, max: 1024);
        OwnBook = new CheckOption("OwnBook", defaultValue: true);
        BookFile = new StringOption("BookFile", defaultValue: "book.bin");
        BookMode = new ComboOption("BookMode", defaultValue: "WeightedRandom", ["WeightedRandom", "BestMove", "UniformRandom"]);
        SyzygyPath = new StringOption("SyzygyPath", defaultValue: string.Empty);
        SyzygyProbeDepth = new SpinOption("SyzygyProbeDepth", defaultValue: 1, min: 1, max: 100);
        UseNnue = new CheckOption("UseNnue", defaultValue: true);
        NnuePath = new StringOption("NnuePath", defaultValue: "./networks");
        MlpThreshold = new SpinOption("MlpThreshold", defaultValue: 350, min: 0, max: 5000);
        LmrBase = new SpinOption("LmrBase", defaultValue: SearchHeuristics.TunedLmrBase, min: 0, max: 250);
        LmrDivision = new SpinOption("LmrDivision", defaultValue: SearchHeuristics.TunedLmrDivision, min: 50, max: 500);
        RfpMargin = new SpinOption("RfpMargin", defaultValue: SearchHeuristics.TunedRfpMargin, min: 10, max: 300);
        NmpBase = new SpinOption("NmpBase", defaultValue: SearchHeuristics.TunedNmpBase, min: 1, max: 10);
        AspirationDelta = new SpinOption("AspirationDelta", defaultValue: SearchHeuristics.TunedAspirationDelta, min: 2, max: 60);
        HistoryThreshold = new SpinOption("HistoryThreshold", defaultValue: SearchHeuristics.TunedHistoryThreshold, min: 500, max: 5000);
        ScoreDropThreshold = new SpinOption("ScoreDropThreshold", defaultValue: 41, min: 10, max: 150);
        RfpImprovingMultiplier = new SpinOption("RfpImprovingMultiplier", defaultValue: SearchHeuristics.TunedRfpImprovingMultiplier, min: 100, max: 250);
        SingularMargin = new SpinOption("SingularMargin", defaultValue: SearchHeuristics.TunedSingularMargin, min: 1, max: 8);
        QsDeltaMargin = new SpinOption("QsDeltaMargin", defaultValue: SearchHeuristics.TunedQsDeltaMargin, min: 50, max: 500);
        QsSeeHistDiv = new SpinOption("QsSeeHistDiv", defaultValue: SearchHeuristics.TunedQsSeeHistDiv, min: 8, max: 256);
        HistoryBonusSlope = new SpinOption("HistoryBonusSlope", defaultValue: SearchHeuristics.TunedHistoryBonusSlope, min: 50, max: 800);
        HistoryBonusOffset = new SpinOption("HistoryBonusOffset", defaultValue: SearchHeuristics.TunedHistoryBonusOffset, min: 0, max: 800);
        HistoryMaxBonus = new SpinOption("HistoryMaxBonus", defaultValue: 2000, min: 200, max: 5000);
        HistoryMaxMalus = new SpinOption("HistoryMaxMalus", defaultValue: 2000, min: 200, max: 5000);
        HighMarginHistoryThreshold = new SpinOption("HighMarginHistoryThreshold", defaultValue: SearchHeuristics.TunedHighMarginHistoryThreshold, min: 40, max: 400);
        FailLowParentBonusPct = new SpinOption("FailLowParentBonusPct", defaultValue: SearchHeuristics.TunedFailLowParentBonusPct, min: 0, max: 100);
        CorrHistDivisor = new SpinOption("CorrHistDivisor", defaultValue: SearchHeuristics.TunedCorrHistDivisor, min: 256, max: 8192);
        CorrHistMax = new SpinOption("CorrHistMax", defaultValue: SearchHeuristics.TunedCorrHistMax, min: 16, max: 256);
        FutilityMarginD1D2 = new SpinOption("FutilityMarginD1D2", defaultValue: SearchHeuristics.TunedFutilityMarginD1D2, min: 50, max: 350);
        FutilityMarginD3 = new SpinOption("FutilityMarginD3", defaultValue: SearchHeuristics.TunedFutilityMarginD3, min: 30, max: 300);
        ExtFutilityBase = new SpinOption("ExtFutilityBase", defaultValue: SearchHeuristics.TunedExtFutilityBase, min: 20, max: 300);
        ExtFutilityMargin = new SpinOption("ExtFutilityMargin", defaultValue: SearchHeuristics.TunedExtFutilityMargin, min: 20, max: 200);
        LmpBase = new SpinOption("LmpBase", defaultValue: SearchHeuristics.TunedLmpBase, min: 1, max: 12);
        LmpMultiplier = new SpinOption("LmpMultiplier", defaultValue: SearchHeuristics.TunedLmpMultiplier, min: 1, max: 6);
        SeeCaptureMargin = new SpinOption("SeeCaptureMargin", defaultValue: SearchHeuristics.TunedSeeCaptureMargin, min: 10, max: 200);
        SeeQuietMargin = new SpinOption("SeeQuietMargin", defaultValue: SearchHeuristics.TunedSeeQuietMargin, min: 10, max: 150);
        RazorMargin = new SpinOption("RazorMargin", defaultValue: SearchHeuristics.TunedRazorMargin, min: 100, max: 600);
        ProbCutMargin = new SpinOption("ProbCutMargin", defaultValue: SearchHeuristics.TunedProbCutMargin, min: 60, max: 400);
        IirMinDepth = new SpinOption("IirMinDepth", defaultValue: SearchHeuristics.TunedIirMinDepth, min: 2, max: 8);
        IirDepthDiff = new SpinOption("IirDepthDiff", defaultValue: SearchHeuristics.TunedIirDepthDiff, min: 1, max: 8);
        LmrPv = new SpinOption("LmrPv", defaultValue: SearchHeuristics.TunedLmrPv, min: 0, max: 2048);
        LmrImproving = new SpinOption("LmrImproving", defaultValue: SearchHeuristics.TunedLmrImproving, min: 0, max: 2048);
        LmrCutNode = new SpinOption("LmrCutNode", defaultValue: SearchHeuristics.TunedLmrCutNode, min: 0, max: 2048);
        LmrTtCapture = new SpinOption("LmrTtCapture", defaultValue: SearchHeuristics.TunedLmrTtCapture, min: 0, max: 2048);
        LmrCounterMove = new SpinOption("LmrCounterMove", defaultValue: SearchHeuristics.TunedLmrCounterMove, min: 0, max: 2048);
        LmrKingRing = new SpinOption("LmrKingRing", defaultValue: SearchHeuristics.TunedLmrKingRing, min: 0, max: 1536);
        LmrOpponentWorsening = new SpinOption("LmrOpponentWorsening", defaultValue: SearchHeuristics.TunedLmrOpponentWorsening, min: 0, max: 1024);
        LmrStatDiv = new SpinOption("LmrStatDiv", defaultValue: SearchHeuristics.TunedLmrStatDiv, min: 2, max: 32);
        MoveOverhead = new SpinOption("Move Overhead", defaultValue: TimeManager.SafetyLagMs, min: 0, max: 5000);
        TimeMovesToGo = new SpinOption("TimeMovesToGo", defaultValue: 30, min: 15, max: 65);
        TimeIncFactor = new SpinOption("TimeIncFactor", defaultValue: 81, min: 20, max: 100);
        TimeHardMultiplier = new SpinOption("TimeHardMultiplier", defaultValue: 180, min: 110, max: 260);
        TimeSoftHardRatio = new SpinOption("TimeSoftHardRatio", defaultValue: 57, min: 40, max: 80);
        TimeFlipScale = new SpinOption("TimeFlipScale", defaultValue: 154, min: 105, max: 250);
        TimeStableScale = new SpinOption("TimeStableScale", defaultValue: 72, min: 40, max: 100);
        TimeScoreDropScale = new SpinOption("TimeScoreDropScale", defaultValue: 139, min: 105, max: 220);
        TimeFailLowScale = new SpinOption("TimeFailLowScale", defaultValue: 138, min: 105, max: 230);
        TimeNetMode = new ComboOption("TimeNetMode", defaultValue: "Full", ["Off", "DepthOnly", "Full"]);
        TimeNetFile = new StringOption("TimeNetFile", defaultValue: string.Empty);
        TimeNetFastPathMs = new SpinOption("TimeNetFastPathMs", defaultValue: 5000, min: 0, max: 30000);
        SoftScaleClampMin = new SpinOption("SoftScaleClampMin", defaultValue: 65, min: 30, max: 100);
        SoftScaleClampMax = new SpinOption("SoftScaleClampMax", defaultValue: 160, min: 100, max: 250);
        HardHeadroomMin = new SpinOption("HardHeadroomMin", defaultValue: 120, min: 100, max: 250);
        HardHeadroomMax = new SpinOption("HardHeadroomMax", defaultValue: 260, min: 150, max: 500);
        TimeNetStabilityScale = new SpinOption("TimeNetStabilityScale", defaultValue: 85, min: 50, max: 110);
        TimeNetFlipScale = new SpinOption("TimeNetFlipScale", defaultValue: 125, min: 100, max: 200);
        TimeNetScoreDropScale = new SpinOption("TimeNetScoreDropScale", defaultValue: 120, min: 100, max: 200);
        TimeNetNodeFracWeight = new SpinOption("TimeNetNodeFracWeight", defaultValue: 50, min: 0, max: 150);
        TimeNetRelaxEarlyCheck = new CheckOption("TimeNetRelaxEarlyCheck", defaultValue: false);
        TimeNetSmartIterStop = new CheckOption("TimeNetSmartIterStop", defaultValue: false);
        TimeNetAspirationPrior = new CheckOption("TimeNetAspirationPrior", defaultValue: false);
        TimeNetHorizonPruning = new CheckOption("TimeNetHorizonPruning", defaultValue: false);
#if TIME_TELEMETRY
        TimeTelemetryPath = new StringOption("TimeTelemetryPath", defaultValue: string.Empty);
        TimeTelemetryJitterPct = new SpinOption("TimeTelemetryJitterPct", defaultValue: 0, min: 0, max: 50);
#endif

        Register(SearchTraceFile);
        Register(Hash);
        Register(Threads);
        Register(OwnBook);
        Register(BookFile);
        Register(BookMode);
        Register(SyzygyPath);
        Register(SyzygyProbeDepth);
        Register(UseNnue);
        Register(NnuePath);
        Register(MlpThreshold);
        Register(LmrBase);
        Register(LmrDivision);
        Register(RfpMargin);
        Register(RazorMargin);
        Register(NmpBase);
        Register(AspirationDelta);
        Register(HistoryThreshold);
        Register(ScoreDropThreshold);
        Register(RfpImprovingMultiplier);
        Register(SingularMargin);
        Register(QsDeltaMargin);
        Register(QsSeeHistDiv);
        Register(HistoryBonusSlope);
        Register(HistoryBonusOffset);
        Register(HistoryMaxBonus);
        Register(HistoryMaxMalus);
        Register(HighMarginHistoryThreshold);
        Register(FailLowParentBonusPct);
        Register(CorrHistDivisor);
        Register(CorrHistMax);
        Register(FutilityMarginD1D2);
        Register(FutilityMarginD3);
        Register(ExtFutilityBase);
        Register(ExtFutilityMargin);
        Register(LmpBase);
        Register(LmpMultiplier);
        Register(SeeCaptureMargin);
        Register(SeeQuietMargin);
        Register(ProbCutMargin);
        Register(IirMinDepth);
        Register(IirDepthDiff);
        Register(LmrPv);
        Register(LmrImproving);
        Register(LmrCutNode);
        Register(LmrTtCapture);
        Register(LmrCounterMove);
        Register(LmrKingRing);
        Register(LmrOpponentWorsening);
        Register(LmrStatDiv);
        Register(MoveOverhead);
        Register(TimeMovesToGo);
        Register(TimeIncFactor);
        Register(TimeHardMultiplier);
        Register(TimeSoftHardRatio);
        Register(TimeFlipScale);
        Register(TimeStableScale);
        Register(TimeScoreDropScale);
        Register(TimeFailLowScale);
        Register(TimeNetMode);
        Register(TimeNetFile);
        Register(TimeNetFastPathMs);
        Register(SoftScaleClampMin);
        Register(SoftScaleClampMax);
        Register(HardHeadroomMin);
        Register(HardHeadroomMax);
        Register(TimeNetStabilityScale);
        Register(TimeNetFlipScale);
        Register(TimeNetScoreDropScale);
        Register(TimeNetNodeFracWeight);
        Register(TimeNetRelaxEarlyCheck);
        Register(TimeNetSmartIterStop);
        Register(TimeNetAspirationPrior);
        Register(TimeNetHorizonPruning);
#if TIME_TELEMETRY
        Register(TimeTelemetryPath);
        Register(TimeTelemetryJitterPct);
#endif
    }

    public void Register(UciOption option)
    {
        _options[option.Name] = option;
    }

    public bool TrySetValue(string name, string? value)
    {
        if (_options.TryGetValue(name, out var option))
        {
            return option.TrySetValue(value);
        }
        return false;
    }

    public IEnumerable<UciOption> All => _options.Values;

    public IEnumerable<string> GetDeclarations()
    {
        foreach (var opt in _options.Values)
        {
            yield return opt.GetUciDeclaration();
        }
    }
}
