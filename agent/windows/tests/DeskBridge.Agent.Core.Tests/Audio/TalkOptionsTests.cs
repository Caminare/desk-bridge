using DeskBridge.Agent.Core.Audio;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Audio;

public class TalkOptionsTests
{
    private static TalkOptions Read(Dictionary<string, string> env, List<string>? warnings = null) =>
        TalkOptions.FromEnvironment(k => env.GetValueOrDefault(k), warnings is null ? null : warnings.Add);

    [Fact]
    public void Defaults_when_nothing_is_set()
    {
        TalkOptions o = Read(new());
        Assert.Equal(new TalkOptions(60, 200, "CABLE Input"), o);
        Assert.Equal(2880, o.TargetSamples);
        Assert.Equal(9600, o.MaxSamples);
    }

    [Fact]
    public void Reads_valid_values_and_ignores_bad_ones()
    {
        Assert.Equal(new TalkOptions(100, 400, "My Cable"),
            Read(new() { ["DESKBRIDGE_TALK_TARGET_MS"] = "100", ["DESKBRIDGE_TALK_MAX_MS"] = " 400 ", ["DESKBRIDGE_TALK_DEVICE"] = " My Cable " }));

        var warnings = new List<string>();
        TalkOptions o = Read(new() { ["DESKBRIDGE_TALK_TARGET_MS"] = "5", ["DESKBRIDGE_TALK_MAX_MS"] = "abc", ["DESKBRIDGE_TALK_DEVICE"] = "  " }, warnings);
        Assert.Equal(new TalkOptions(60, 200, "CABLE Input"), o);
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void The_maximum_is_never_below_the_target()
    {
        Assert.Equal(new TalkOptions(300, 300, "CABLE Input"), Read(new() { ["DESKBRIDGE_TALK_TARGET_MS"] = "300" }));
        var warnings = new List<string>();
        Assert.Equal(new TalkOptions(100, 200, "CABLE Input"),
            Read(new() { ["DESKBRIDGE_TALK_TARGET_MS"] = "100", ["DESKBRIDGE_TALK_MAX_MS"] = "50" }, warnings));
        Assert.Single(warnings);
    }
}
