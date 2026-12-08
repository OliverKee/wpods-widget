using Xunit;

namespace WPods.Widget.Tests;

public class PodsStateTests
{
    // Lines taken from a real WPods 0.4.5 log (AirPods Pro 3).
    private const string SessionUp = "2026-12-08 10:40:08.556 [2] INFO ui: session none -> A1B2C3D4E5F6";
    private const string SessionDown = "2026-12-08 11:40:08.556 [2] INFO ui: session A1B2C3D4E5F6 -> none";
    private const string Battery = "2026-12-08 10:46:40.903 [19] RX aap: 0400040004000304014E020102015202010801000401";
    private const string Heart = "2026-12-08 10:53:17.846 [26] RX aap: 040004001700000010001D0008D55110033A1608141A120145EECD020190E6781CC600000000100000";

    private static PodsState StateWith(params string[] lines)
    {
        var state = new PodsState();
        foreach (string line in lines)
        {
            state.Apply(line);
        }
        return state;
    }

    [Fact]
    public void Session_line_sets_connected()
    {
        Assert.True(StateWith(SessionUp).Connected);
        Assert.False(StateWith(SessionUp, SessionDown).Connected);
    }

    [Fact]
    public void Session_status_line_is_not_a_session_change()
    {
        PodsState state = StateWith(SessionUp, Battery);
        Assert.False(state.Apply("2026-12-08 10:40:08.700 [2] INFO ui: session status Initializing -> Ready"));
        Assert.Equal(78, state.Left.Percent);
    }

    [Fact]
    public void Battery_packet_sets_left_and_right_and_leaves_silent_case_empty()
    {
        PodsState state = StateWith(SessionUp, Battery);
        Assert.Equal(new BatteryLevel(78, Charging: false, Stale: false), state.Left);
        Assert.Equal(new BatteryLevel(82, Charging: false, Stale: false), state.Right);
        Assert.Null(state.Case.Percent);
    }

    [Fact]
    public void Case_keeps_last_level_as_stale_when_it_stops_reporting()
    {
        PodsState state = StateWith(
            SessionUp,
            "2026-12-08 10:46:40.903 [19] RX aap: 0400040004000304014E020102015202010801480101",
            Battery);
        Assert.Equal(new BatteryLevel(72, Charging: false, Stale: true), state.Case);
    }

    [Theory]
    [InlineData("04014E0201" + "0201520201", 80, 78)]
    [InlineData("04014D0201" + "0201520201", 80, 77)]
    [InlineData("0401FF0201" + "0201520201", 82, 82)]
    [InlineData("04014E0201" + "0201FF0201", 78, 78)]
    public void Buds_average_and_lowest_use_the_buds_that_report(string buds, int average, int lowest)
    {
        PodsState state = StateWith($"2026-12-08 10:46:40.903 [19] RX aap: 04000400040003{buds}0801000401");
        Assert.Equal(average, state.BudsAverage);
        Assert.Equal(lowest, state.BudsLowest);
    }

    [Fact]
    public void Buds_average_is_empty_without_a_battery_report()
    {
        PodsState state = StateWith(SessionUp);
        Assert.Null(state.BudsAverage);
        Assert.Null(state.BudsLowest);
    }

    [Fact]
    public void Charging_status_is_reported()
    {
        PodsState state = StateWith("2026-12-08 10:46:40.903 [19] RX aap: 0400040004000304014E010102015205010801480101");
        Assert.True(state.Left.Charging);
        Assert.True(state.Right.Charging);
        Assert.True(state.Case.Charging);
    }

    [Theory]
    [InlineData("0400040009000D02000000", ListeningMode.NoiseCancellation)]
    [InlineData("0400040009000D03000000", ListeningMode.Transparency)]
    [InlineData("0400040009000D04000000", ListeningMode.Adaptive)]
    [InlineData("0400040009000D01000000", ListeningMode.Off)]
    public void Listening_mode_packet_sets_mode(string hex, ListeningMode expected)
    {
        Assert.Equal(expected, StateWith($"2026-12-08 10:46:26.577 [19] RX aap: {hex}").Mode);
    }

    [Fact]
    public void Other_settings_and_sent_packets_do_not_change_mode()
    {
        PodsState state = StateWith(
            "2026-12-08 10:46:26.577 [19] RX aap: 0400040009000D02000000",
            "2026-12-08 10:46:27.000 [19] RX aap: 0400040009001800000000",
            "2026-12-08 10:46:27.949 [2] TX aap: 0400040009000D03000000");
        Assert.Equal(ListeningMode.NoiseCancellation, state.Mode);
    }

    [Fact]
    public void Heart_rate_packet_sets_bpm_time_and_history()
    {
        PodsState state = StateWith(Heart, Heart.Replace("120145EE", "120148EE"));
        Assert.Equal(72, state.HeartBpm);
        Assert.Equal(new DateTime(2026, 12, 8, 10, 53, 17, 846), state.HeartAt);
        Assert.Equal([69, 72], state.HeartHistory);
    }

    [Fact]
    public void Heart_rate_off_line_clears_reading()
    {
        PodsState state = StateWith(Heart, "2026-12-08 10:55:00.000 [2] INFO aap: heart rate Streaming -> Off");
        Assert.Null(state.HeartBpm);
        Assert.Empty(state.HeartHistory);
    }

    [Fact]
    public void Device_info_packet_sets_name()
    {
        PodsState state = StateWith(
            "2026-12-08 10:40:08.599 [14] RX aap: 040004001D0002F2000400416972506F64732050726F2033202D2054657374004133303634004170706C6520496E632E00");
        Assert.Equal("AirPods Pro 3 - Test", state.Name);
    }

    [Fact]
    public void Session_end_and_app_start_clear_everything()
    {
        PodsState ended = StateWith(SessionUp, Battery, Heart, SessionDown);
        Assert.Null(ended.Left.Percent);
        Assert.Null(ended.HeartBpm);

        PodsState restarted = StateWith(SessionUp, Battery, "2026-12-08 12:00:00.000 [2] INFO app: start WPods 0.4.5 args=[] pid=1");
        Assert.False(restarted.Connected);
        Assert.Null(restarted.Left.Percent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("2026-12-08 10:46:26.577 [19] RX aap: 04000400ZZ")]
    [InlineData("2026-12-08 10:46:26.577 [19] RX aap: 0400")]
    [InlineData("2026-12-08 10:46:26.577 [19] RX aap: 040004000400FF04014E")]
    [InlineData("2026-12-08 10:46:26.577 [19] RX aap: 0400040017000000100005000810")]
    public void Malformed_lines_are_ignored(string line)
    {
        PodsState state = StateWith(line);
        Assert.Null(state.Left.Percent);
        Assert.Null(state.HeartBpm);
        Assert.Equal(ListeningMode.Unknown, state.Mode);
    }
}

public class LogTailerTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wpods-widget-test-{Guid.NewGuid():N}.log");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Missing_file_is_reported_and_harmless()
    {
        var tailer = new LogTailer(_path, new PodsState());
        Assert.False(tailer.Poll());
        Assert.False(tailer.FileFound);
    }

    [Fact]
    public void Reads_appended_lines_and_waits_for_a_complete_line()
    {
        var state = new PodsState();
        var tailer = new LogTailer(_path, state);

        File.WriteAllText(_path, "2026-12-08 10:46:26.577 [19] RX aap: 0400040009000D02000000\n2026-12-08 10:46:28.798 [23] RX aap: 04000400");
        Assert.True(tailer.Poll());
        Assert.Equal(ListeningMode.NoiseCancellation, state.Mode);

        File.AppendAllText(_path, "09000D03000000\n");
        Assert.True(tailer.Poll());
        Assert.Equal(ListeningMode.Transparency, state.Mode);

        Assert.False(tailer.Poll());
    }

    [Fact]
    public void Starts_over_when_the_log_is_cut()
    {
        var state = new PodsState();
        var tailer = new LogTailer(_path, state);

        File.WriteAllText(_path,
            "2026-12-08 10:46:40.903 [19] RX aap: 0400040004000304014E020102015202010801000401\n"
            + "2026-12-08 10:46:26.577 [19] RX aap: 0400040009000D02000000\n");
        tailer.Poll();
        Assert.Equal(78, state.Left.Percent);

        File.WriteAllText(_path, "2026-12-08 10:47:00.000 [19] RX aap: 0400040009000D04000000\n");
        Assert.True(tailer.Poll());
        Assert.Equal(ListeningMode.Adaptive, state.Mode);
        Assert.Null(state.Left.Percent);
    }
}
