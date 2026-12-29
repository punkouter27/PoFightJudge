using PoFightJudge.Client.Layout.Components;
using PoFightJudge.Client.Services;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Unit.Client;

/// <summary>Default play preferences stay sane: detailed analysis on, medium spin, Referee hosting, safe 1P mic review.</summary>
public class PreferencesTests
{
    [Fact]
    public void Defaults_are_sane_and_safe()
    {
        var prefs = new Preferences();
        prefs.Effects.Should().BeTrue();
        prefs.Detailed.Should().BeTrue();
        prefs.Heat.Should().Be(TopicField.Heat.Medium);
        prefs.Host.Should().Be(HostPersonaId.Referee);
        prefs.AutoListen.Should().BeTrue();
        prefs.HandsFreeAutoSend.Should().BeFalse();
        prefs.Muted.Should().BeFalse();
    }
}
