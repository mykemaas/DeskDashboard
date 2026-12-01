using DeskDashboard.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.Core.Tests;

public class LogBufferTests
{
    [Fact]
    public void Keeps_the_last_500_lines_and_raises_Added()
    {
        var buffer = new LogBuffer();
        var added = 0;
        buffer.Added += (_, _) => added++;
        var logger = new LogBufferProvider(buffer).CreateLogger("DeskDashboard.Core.Weather.WeatherService");

        for (var i = 0; i < 520; i++)
            logger.LogInformation("line {N}", i);

        var lines = buffer.Snapshot();
        Assert.Equal(LogBuffer.Capacity, lines.Count);
        Assert.Equal("line 20", lines[0].Message);
        Assert.Equal("line 519", lines[^1].Message);
        Assert.Equal("WeatherService", lines[0].Category);
        Assert.Equal("info", lines[0].LevelText);
        Assert.Equal(520, added);
    }

    [Fact]
    public void Clear_empties_it_and_long_messages_are_cut()
    {
        var buffer = new LogBuffer();
        var logger = new LogBufferProvider(buffer).CreateLogger("X");
        logger.LogWarning("{Page}", new string('x', 5000));
        Assert.StartsWith(new string('x', LogBufferProvider.MaxMessageLength) + "…", buffer.Snapshot()[0].Message);
        buffer.Clear();
        Assert.Empty(buffer.Snapshot());
        logger.LogInformation("after");
        Assert.Single(buffer.Snapshot());
    }

    [Fact]
    public void Exceptions_are_summarised_on_the_line()
    {
        var buffer = new LogBuffer();
        new LogBufferProvider(buffer).CreateLogger("X").LogWarning(new IOException("disk full"), "save failed");
        Assert.Equal("save failed (IOException: disk full)", buffer.Snapshot()[0].Message);
        Assert.Equal("warn", buffer.Snapshot()[0].LevelText);
    }
}
