using MacroPop.Core.Models;
using Xunit;

namespace MacroPop.Tests;

public class StopCommandTests
{
    [Fact]
    public void Parses_stop_lines()
    {
        var r = StepScript.Parse("stop\nstop if Level up\nstart if level up\nstop Farm", n => n == "Farm" ? "id1" : null);
        Assert.True(r.Ok, string.Join(", ", r.Errors));
        var s = r.Steps.Cast<ControlStep>().ToList();
        Assert.Equal(ControlAction.StopMacro, s[0].Action);
        Assert.Equal((ControlAction.StopIf, "Level up"), (s[1].Action, s[1].Target));
        Assert.Equal((ControlAction.StartIf, "level up"), (s[2].Action, s[2].Target));
        Assert.Equal((ControlAction.StopOtherMacro, "id1"), (s[3].Action, s[3].Target));
    }

    [Fact]
    public void Start_still_starts_macros()
    {
        var r = StepScript.Parse("start Farm", n => "id1");
        Assert.IsType<RunMacroStep>(Assert.Single(r.Steps));
    }

    [Fact]
    public void Unknown_names_are_errors()
    {
        Assert.False(StepScript.Parse("stop if Nope", null, _ => false).Ok);
        Assert.False(StepScript.Parse("stop if", null, _ => true).Ok);
        Assert.False(StepScript.Parse("stop Nope", _ => null).Ok);
        Assert.True(StepScript.Parse("stop if Yes", null, n => n == "Yes").Ok);
    }

    [Fact]
    public void Format_writes_them_back()
    {
        var text = StepScript.Format(new MacroStep[]
        {
            new ControlStep { Action = ControlAction.StopMacro },
            new ControlStep { Action = ControlAction.StopIf, Target = "A" },
            new ControlStep { Action = ControlAction.StartIf, Target = "A" },
            new ControlStep { Action = ControlAction.StopOtherMacro, Target = "id1", TargetName = "Farm" },
        });
        Assert.Equal("stop\nstop if A\nstart if A\nstop Farm", text.Replace("\r", ""));
    }
}
