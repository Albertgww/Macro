using MacroPop.Core.Input;
using MacroPop.Core.Models;
using MacroPop.Core.Recording;
using Xunit;

namespace MacroPop.Tests;

public class MousePathTests
{
    [Fact]
    public void Recording_ShowsOnlyActions_WithOnePathBetweenThem()
    {
        var r = new MacroRecorder(new RecordingSettings { IgnoreMouseMovement = false, MinMoveIntervalMs = 0, MinWaitMs = 1 });
        r.Start(0);
        r.Add(InputEvent.Mouse(0x01, true, 10, 10, 0));
        r.Add(InputEvent.Mouse(0x01, false, 10, 10, 50));
        for (int i = 1; i <= 20; i++) r.Add(InputEvent.Move(10 + i * 5, 10, 50 + i * 10));
        r.Add(InputEvent.Mouse(0x01, true, 110, 10, 300));
        var steps = r.Stop();

        Assert.Equal(new[] { "Mouse Click", "Wait", "Mouse Click", "Mouse Path", "Mouse Click" }, steps.Select(s => s.Kind).Take(5));
        var path = (MousePathStep)steps[3];
        Assert.Equal(20, path.Points.Count);
        Assert.Equal(250, path.DurationMs); // the whole gap between the two clicks
    }

    [Fact]
    public void ChangingTheTime_ScalesEveryPoint_KeepsThePath()
    {
        var path = new MousePathStep
        {
            RecordedMs = 400, DurationMs = 400,
            Points = { new() { X = 1, Y = 1, T = 0 }, new() { X = 2, Y = 2, T = 100 }, new() { X = 3, Y = 3, T = 300 } },
        };
        path.DurationMs = 200;
        Assert.Equal(new[] { 0.0, 50.0, 150.0 }, Enumerable.Range(0, 3).Select(path.TimeOf));
        Assert.Equal(new[] { 1, 2, 3 }, path.Points.Select(p => p.X));
    }

    [Fact]
    public void Collapse_KeepsSingleMovesAndPlainWaits()
    {
        var steps = new List<MacroStep> { new KeyStep(), new WaitStep { Ms = 5 }, new MouseMoveStep { X = 1 }, new WaitStep { Ms = 5 }, new KeyStep() };
        Assert.Same(steps, MousePathStep.Collapse(steps));
    }

    [Fact]
    public void Clone_CopiesPoints()
    {
        var a = new MousePathStep { Points = { new() { X = 1 } } };
        var b = (MousePathStep)a.Clone();
        b.Points[0].X = 9;
        Assert.Equal(1, a.Points[0].X);
    }
}
