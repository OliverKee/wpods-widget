using Xunit;

namespace WPods.Widget.Tests;

public class ModeSwitcherTests
{
    // hotkeys section as WPods 0.4.5 writes it.
    private const string Settings = """
        {
          "lastUsed": "A1B2C3D4E5F6",
          "hotkeys": {
            "bindings": {
              "noise.cycle": { "vk": 78, "mods": 9 },
              "noise.transparency": { "vk": 99, "mods": 3 },
              "noise.adaptive": { "vk": 98, "mods": 3 },
              "noise.noiseCancellation": { "vk": 97, "mods": 3 }
            },
            "sounds": true
          }
        }
        """;

    [Fact]
    public void Reads_the_three_mode_shortcuts()
    {
        IReadOnlyDictionary<ListeningMode, Shortcut> shortcuts = ModeSwitcher.ParseShortcuts(Settings);
        Assert.Equal(3, shortcuts.Count);
        Assert.Equal(new Shortcut(97, 3), shortcuts[ListeningMode.NoiseCancellation]);
        Assert.Equal(new Shortcut(98, 3), shortcuts[ListeningMode.Adaptive]);
        Assert.Equal(new Shortcut(99, 3), shortcuts[ListeningMode.Transparency]);
    }

    [Fact]
    public void Unbound_modes_are_left_out()
    {
        IReadOnlyDictionary<ListeningMode, Shortcut> shortcuts = ModeSwitcher.ParseShortcuts(
            """{ "hotkeys": { "bindings": { "noise.adaptive": { "vk": 98, "mods": 3 } } } }""");
        Assert.Equal([ListeningMode.Adaptive], shortcuts.Keys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "hotkeys": { "bindings": null, "sounds": true } }""")]
    [InlineData("""{ "hotkeys": { "bindings": { "noise.adaptive": null } } }""")]
    [InlineData("""{ "hotkeys": { "bindings": { "noise.adaptive": { "vk": 0, "mods": 3 } } } }""")]
    [InlineData("""{ "hotkeys": { "bindings": { "noise.adaptive": { "vk": 98, "mods": 99 } } } }""")]
    [InlineData("""{ "hotkeys": { "bindings": { "noise.adaptive": { "vk": "98" } } } }""")]
    public void Missing_or_malformed_bindings_give_no_shortcuts(string json)
    {
        Assert.Empty(ModeSwitcher.ParseShortcuts(json));
    }

    [Fact]
    public void Missing_settings_file_gives_no_shortcuts()
    {
        Assert.Empty(ModeSwitcher.LoadShortcuts(Path.Combine(Path.GetTempPath(), $"wpods-widget-missing-{Guid.NewGuid():N}.json")));
    }

    [Theory]
    [InlineData(ListeningMode.NoiseCancellation, ListeningMode.Adaptive)]
    [InlineData(ListeningMode.Adaptive, ListeningMode.Transparency)]
    [InlineData(ListeningMode.Transparency, ListeningMode.NoiseCancellation)]
    [InlineData(ListeningMode.Off, ListeningMode.NoiseCancellation)]
    [InlineData(ListeningMode.Unknown, ListeningMode.NoiseCancellation)]
    public void Next_mode_follows_the_cycle(ListeningMode current, ListeningMode expected)
    {
        ListeningMode[] all = [ListeningMode.NoiseCancellation, ListeningMode.Adaptive, ListeningMode.Transparency];
        Assert.Equal(expected, ModeSwitcher.NextMode(current, all));
    }

    [Fact]
    public void Next_mode_skips_modes_without_a_shortcut()
    {
        ListeningMode[] bound = [ListeningMode.NoiseCancellation, ListeningMode.Transparency];
        Assert.Equal(ListeningMode.Transparency, ModeSwitcher.NextMode(ListeningMode.NoiseCancellation, bound));
        Assert.Equal(ListeningMode.Transparency, ModeSwitcher.NextMode(ListeningMode.Adaptive, bound));
        Assert.Equal(ListeningMode.NoiseCancellation, ModeSwitcher.NextMode(ListeningMode.Off, bound));
    }

    [Fact]
    public void Next_mode_is_null_when_there_is_nowhere_to_go()
    {
        Assert.Null(ModeSwitcher.NextMode(ListeningMode.Adaptive, []));
        Assert.Null(ModeSwitcher.NextMode(ListeningMode.Adaptive, [ListeningMode.Adaptive]));
    }

    [Fact]
    public void Keys_are_modifiers_first_then_the_key()
    {
        Assert.Equal([0x11, 0x12, 0x61], ModeSwitcher.KeysOf(new Shortcut(0x61, 3)));
        Assert.Equal([0x11, 0x12, 0x10, 0x5B, 0x4E], ModeSwitcher.KeysOf(new Shortcut(0x4E, 15)));
        Assert.Equal([0x7C], ModeSwitcher.KeysOf(new Shortcut(0x7C, 0)));
    }
}
