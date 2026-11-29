using MacroPop.Core.Models;
using MacroPop.Storage;
using Xunit;

namespace MacroPop.Tests;

public class StepMoveAndClipboardTests
{
    private static WaitStep W(int ms) => new() { Ms = ms };
    private static IfStep If(bool folded = false) => new() { Rule = new MacroRule { Collapsed = folded } };

    private static int[] Order(IEnumerable<MacroStep> steps) =>
        steps.Select(s => s is WaitStep w ? w.Ms : s is IfStep ? -1 : -2).ToArray();

    private static List<MacroStep> Moved(List<MacroStep> steps, int i, int delta)
    {
        int to = StepBlocks.MoveTarget(steps, i, delta, out int count);
        Assert.True(to >= 0);
        StepBlocks.MoveRange(steps, i, count, to);
        return steps;
    }

    [Fact]
    public void Plain_steps_swap()
    {
        var s = new List<MacroStep> { W(1), W(2), W(3) };
        Assert.Equal(new[] { 2, 1, 3 }, Order(Moved(s, 1, -1)));
        Assert.Equal(new[] { 1, 2, 3 }, Order(Moved(s, 0, 1)));
    }

    [Fact]
    public void Cannot_move_past_the_ends()
    {
        var s = new List<MacroStep> { W(1), W(2) };
        Assert.Equal(-1, StepBlocks.MoveTarget(s, 0, -1, out _));
        Assert.Equal(-1, StepBlocks.MoveTarget(s, 1, 1, out _));
    }

    [Fact]
    public void Step_goes_into_and_out_of_an_open_box_one_row_at_a_time()
    {
        // 1, IF, 2, END, 3 : moving 3 up goes inside the box (before END IF).
        var s = new List<MacroStep> { W(1), If(), W(2), new EndIfStep(), W(3) };
        Assert.Equal(new[] { 1, -1, 2, 3, -2 }, Order(Moved(s, 4, -1)));
        // and down again leaves it
        Assert.Equal(new[] { 1, -1, 2, -2, 3 }, Order(Moved(s, 3, 1)));
    }

    [Fact]
    public void Step_jumps_over_a_folded_box()
    {
        var up = new List<MacroStep> { W(1), If(folded: true), W(2), new EndIfStep(), W(3) };
        Assert.Equal(new[] { 1, 3, -1, 2, -2 }, Order(Moved(up, 4, -1)));

        var down = new List<MacroStep> { W(1), If(folded: true), W(2), new EndIfStep(), W(3) };
        Assert.Equal(new[] { -1, 2, -2, 1, 3 }, Order(Moved(down, 0, 1)));
    }

    [Fact]
    public void Step_jumps_over_a_folded_box_inside_an_open_one()
    {
        // IF(open), IF(folded), 2, END, END, 3 : moving 3 up first enters the open box, then jumps the folded one.
        var s = new List<MacroStep> { If(), If(folded: true), W(2), new EndIfStep(), new EndIfStep(), W(3) };
        Moved(s, 5, -1);
        Assert.IsType<WaitStep>(s[4]);
        Moved(s, 4, -1);
        Assert.Equal(3, ((WaitStep)s[1]).Ms);
        Assert.True(s[2] is IfStep { Rule.Collapsed: true });
    }

    [Fact]
    public void A_box_moves_whole()
    {
        var s = new List<MacroStep> { W(1), If(), W(2), new EndIfStep(), W(3) };
        Assert.Equal(new[] { -1, 2, -2, 1, 3 }, Order(Moved(s, 1, -1)));
        Assert.Equal(new[] { 1, -1, 2, -2, 3 }, Order(Moved(s, 0, 1)));
    }

    [Fact]
    public void Pasted_ifs_get_new_ids_and_keep_links_between_them()
    {
        var a = If();
        var b = If();
        b.Rule.UntilRuleId = a.Rule.Id;
        var c = If();
        c.Rule.UntilRuleId = "not-copied";
        string oldA = a.Rule.Id;

        var steps = new List<MacroStep> { a, new EndIfStep(), b, new EndIfStep(), c, new EndIfStep() };
        StepBlocks.FreshIds(steps);

        Assert.NotEqual(oldA, a.Rule.Id);
        Assert.Equal(a.Rule.Id, b.Rule.UntilRuleId);
        Assert.Equal("not-copied", c.Rule.UntilRuleId);
    }

    [Fact]
    public void Copy_and_paste_round_trip()
    {
        var src = new Macro { Name = "src", ScreenWidth = 1920, ScreenHeight = 1080 };
        var f = If();
        f.Rule.Script = "click 10,20";
        var text = StepClipboard.Copy(src, new MacroStep[] { W(5), f, new EndIfStep() });

        var pasted = StepClipboard.Parse(text);
        Assert.NotNull(pasted);
        Assert.Equal(3, pasted!.Steps.Count);
        Assert.Equal(5, ((WaitStep)pasted.Steps[0]).Ms);
        var g = Assert.IsType<IfStep>(pasted.Steps[1]);
        Assert.Equal("click 10,20", g.Rule.Script);
        Assert.NotEqual(f.Rule.Id, g.Rule.Id);
        Assert.IsType<EndIfStep>(pasted.Steps[2]);

        Assert.False(pasted.OtherScreenThan(new Macro { ScreenWidth = 1920, ScreenHeight = 1080 }));
        Assert.True(pasted.OtherScreenThan(new Macro { ScreenWidth = 2560, ScreenHeight = 1440 }));
    }

    [Fact]
    public void A_shared_macro_pastes_as_its_steps()
    {
        var m = new Macro { Name = "shared", Steps = new List<MacroStep> { W(1), W(2) } };
        var pasted = StepClipboard.Parse(ConfigStore.ExportText(new[] { m }));
        Assert.Equal(new[] { 1, 2 }, Order(pasted!.Steps));
        Assert.NotSame(m.Steps[0], pasted.Steps[0]);
    }

    [Fact]
    public void Other_text_is_not_pasted()
    {
        Assert.Null(StepClipboard.Parse("hello"));
        Assert.Null(StepClipboard.Parse(""));
        Assert.Null(StepClipboard.Parse(ConfigStore.ExportText(new[] { new Macro { Name = "empty" } })));
    }
}
