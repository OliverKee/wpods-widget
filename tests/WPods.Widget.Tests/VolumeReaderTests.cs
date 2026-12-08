using Xunit;

namespace WPods.Widget.Tests;

public class VolumeReaderTests
{
    // Playback devices as Windows names them with WPods installed and two pairs known.
    private static readonly AudioEndpoint[] Endpoints =
    [
        new("speakers", "Speakers (Realtek(R) Audio)"),
        new("dock", "Headphones (HP USB-C Dock Audio Headset)"),
        new("pods-findmy", "Headphones (2- AirPods Pro 3 - Sample - Find My)"),
        new("pods-a2dp", "Headset (A2DP, AirPods Pro 3 - Sample)"),
        new("old-pods", "Headphones (AirPods Pro Sample - Find My)"),
    ];

    [Fact]
    public void Picks_the_default_device_when_it_belongs_to_the_pair()
    {
        Assert.Equal("pods-a2dp", VolumeReader.PickEndpoint(Endpoints, "pods-a2dp", "AirPods Pro 3 - Sample"));
        Assert.Equal("pods-findmy", VolumeReader.PickEndpoint(Endpoints, "pods-findmy", "AirPods Pro 3 - Sample"));
    }

    [Fact]
    public void Picks_the_first_device_of_the_pair_when_another_device_is_the_default()
    {
        Assert.Equal("pods-findmy", VolumeReader.PickEndpoint(Endpoints, "speakers", "AirPods Pro 3 - Sample"));
        Assert.Equal("pods-findmy", VolumeReader.PickEndpoint(Endpoints, null, "AirPods Pro 3 - Sample"));
    }

    [Fact]
    public void Does_not_pick_a_different_pair()
    {
        Assert.Equal("old-pods", VolumeReader.PickEndpoint(Endpoints, "pods-a2dp", "AirPods Pro Sample"));
    }

    [Fact]
    public void Name_match_ignores_case()
    {
        Assert.Equal("pods-a2dp", VolumeReader.PickEndpoint(Endpoints, "pods-a2dp", "airpods pro 3 - sample"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Unknown_name_falls_back_to_any_AirPods_device(string? name)
    {
        Assert.Equal("pods-a2dp", VolumeReader.PickEndpoint(Endpoints, "pods-a2dp", name));
        Assert.Equal("pods-findmy", VolumeReader.PickEndpoint(Endpoints, "speakers", name));
    }

    [Fact]
    public void No_matching_device_gives_null()
    {
        Assert.Null(VolumeReader.PickEndpoint(Endpoints, "speakers", "Some Other Headphones"));
        Assert.Null(VolumeReader.PickEndpoint([], null, "AirPods Pro 3 - Sample"));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(133, 50)]
    [InlineData(266, 100)]
    [InlineData(66.5, 25)]
    [InlineData(-20, 0)]
    [InlineData(400, 100)]
    public void Slider_position_maps_to_percent_and_stays_in_range(double x, int expected)
    {
        Assert.Equal(expected, VolumeReader.PercentAt(x, 266));
    }

    [Fact]
    public void Slider_without_width_gives_zero()
    {
        Assert.Equal(0, VolumeReader.PercentAt(10, 0));
    }

    [Fact]
    public void Setting_without_a_device_fails_quietly()
    {
        var reader = new VolumeReader();
        Assert.False(reader.SetLevel(50));
        Assert.False(reader.SetMuted(true));
    }

    [Fact]
    public void Reading_on_this_machine_does_not_throw()
    {
        // Whatever devices exist here: the result is a valid level or nothing.
        VolumeLevel? level = new VolumeReader().Read("no such headphones", reselect: true);
        Assert.Null(level);
    }
}
