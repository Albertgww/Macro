using System.Globalization;
using System.Text;
using MacroPop.Core.Input;

namespace MacroPop.Core.Models;

/// <summary>
/// A small text language for steps, one command per line, so rule scripts are easy to type:
/// <code>
/// click 1480,45          click right 200,300     double 10,10     click (at the cursor)
/// mouse down left        mouse up left           move 500,400
/// key E                  key ctrl+c              key down shift   key up shift
/// type hello world       wait 1500               wait 1.5s        scroll -3
/// run Other macro        (runs it and waits)     start Other macro (runs it at the same time)
/// stop                   (stops this macro)      stop Other macro  (stops that macro)
/// stop if Level up       (that IF stops checking for the rest of the run)
/// start if Level up      (it checks again)
/// # a comment
/// </code>
/// </summary>
public static class StepScript
{
    public const string Help =
        "click 1480,45 · click right 200,300 · double 10,10 · move 500,400 · mouse down left · mouse up left · " +
        "key E · key ctrl+c · key down shift · key up shift · type hello · wait 1500 · wait 1.5s · scroll -3 · " +
        "run Macro name (waits) · start Macro name (same time) · stop (this macro) · stop Macro name · " +
        "stop if IF name · start if IF name · # comment";

    public sealed record Result(List<MacroStep> Steps, List<string> Errors)
    {
        public bool Ok => Errors.Count == 0;
    }

    /// <param name="findMacroId">Looks up a macro id by name for "run"/"start"/"stop"; null = those lines are errors.</param>
    /// <param name="ifExists">Whether the macro has an IF with this name, for "stop if"/"start if"; null = not checked.</param>
    public static Result Parse(string? text, Func<string, string?>? findMacroId = null, Func<string, bool>? ifExists = null)
    {
        var steps = new List<MacroStep>();
        var errors = new List<string>();
        var lines = (text ?? "").Replace("\r", "").Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            var line = lines[n].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            try { steps.AddRange(ParseLine(line, findMacroId, ifExists)); }
            catch (FormatException ex) { errors.Add($"line {n + 1}: {ex.Message}"); }
        }
        return new Result(steps, errors);
    }

    /// <summary>"if Name" after stop/start: the IF's name, or null when the line is about a macro.</summary>
    private static string? IfName(string[] words, string rest, string cmd, Func<string, bool>? ifExists)
    {
        if (words.Length == 0 || !words[0].Equals("if", StringComparison.OrdinalIgnoreCase)) return null;
        var name = rest[2..].Trim();
        if (name.Length == 0) throw new FormatException($"write '{cmd} if' and the IF's name");
        if (ifExists is not null && !ifExists(name)) throw new FormatException($"no IF called '{name}' (give the IF a name first)");
        return name;
    }

    private static IEnumerable<MacroStep> ParseLine(string line, Func<string, string?>? findMacroId, Func<string, bool>? ifExists)
    {
        int sp = line.IndexOf(' ');
        var cmd = (sp < 0 ? line : line[..sp]).ToLowerInvariant();
        var rest = sp < 0 ? "" : line[(sp + 1)..].Trim();
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        switch (cmd)
        {
            case "click":
            case "double":
            {
                var (button, at) = ButtonAndPoint(words);
                yield return new MouseClickStep
                {
                    Button = button,
                    Action = cmd == "double" ? ButtonAction.DoubleClick : ButtonAction.Click,
                    X = at?.X, Y = at?.Y,
                };
                break;
            }
            case "mouse":
            {
                if (words.Length == 0 || words[0].ToLowerInvariant() is not ("down" or "up"))
                    throw new FormatException("write 'mouse down left' or 'mouse up left'");
                var (button, at) = ButtonAndPoint(words.Skip(1).ToArray());
                yield return new MouseClickStep
                {
                    Button = button,
                    Action = words[0].Equals("down", StringComparison.OrdinalIgnoreCase) ? ButtonAction.Down : ButtonAction.Up,
                    X = at?.X, Y = at?.Y,
                };
                break;
            }
            case "move":
            {
                var p = Point(rest) ?? throw new FormatException("write 'move X,Y'");
                yield return new MouseMoveStep { X = p.X, Y = p.Y };
                break;
            }
            case "key":
            {
                if (words.Length == 0) throw new FormatException("write 'key E' or 'key ctrl+c'");
                var action = words[0].ToLowerInvariant() switch { "down" => KeyAction.Down, "up" => KeyAction.Up, _ => KeyAction.Press };
                var keyText = action == KeyAction.Press ? rest : string.Join(' ', words.Skip(1));
                var keys = keyText.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                  .Select(KeyName).ToList();
                if (keys.Count == 0) throw new FormatException("which key?");
                if (action != KeyAction.Press || keys.Count == 1)
                {
                    foreach (var k in keys) yield return new KeyStep { Key = k, Action = action };
                    break;
                }
                // ctrl+shift+s: hold the modifiers, press the last key, let go in reverse.
                foreach (var k in keys.Take(keys.Count - 1)) yield return new KeyStep { Key = k, Action = KeyAction.Down };
                yield return new KeyStep { Key = keys[^1], Action = KeyAction.Press };
                foreach (var k in keys.Take(keys.Count - 1).Reverse()) yield return new KeyStep { Key = k, Action = KeyAction.Up };
                break;
            }
            case "type":
                if (rest.Length == 0) throw new FormatException("write 'type' and the text");
                yield return new TextStep { Text = rest };
                break;
            case "wait":
                yield return new WaitStep { Ms = Duration(rest) };
                break;
            case "scroll":
                if (!int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var notches))
                    throw new FormatException("write 'scroll 3' (up) or 'scroll -3' (down)");
                yield return new ScrollStep { Delta = notches * 120 };
                break;
            case "stop":
            {
                if (rest.Length == 0) { yield return new ControlStep { Action = ControlAction.StopMacro }; break; }
                if (IfName(words, rest, cmd, ifExists) is { } ifName)
                {
                    yield return new ControlStep { Action = ControlAction.StopIf, Target = ifName };
                    break;
                }
                var id = findMacroId?.Invoke(rest) ?? throw new FormatException($"no macro called '{rest}'");
                yield return new ControlStep { Action = ControlAction.StopOtherMacro, Target = id, TargetName = rest };
                break;
            }
            case "start" when IfName(words, rest, cmd, ifExists) is { } startIf:
                yield return new ControlStep { Action = ControlAction.StartIf, Target = startIf };
                break;
            case "run":
            case "start":
            {
                if (rest.Length == 0) throw new FormatException($"write '{cmd}' and a macro name");
                var id = findMacroId?.Invoke(rest) ?? throw new FormatException($"no macro called '{rest}'");
                yield return new RunMacroStep { MacroId = id, MacroName = rest, Wait = cmd == "run" };
                break;
            }
            default:
                throw new FormatException($"unknown command '{cmd}'");
        }
    }

    private static (MouseButton Button, (int X, int Y)? At) ButtonAndPoint(string[] words)
    {
        var button = MouseButton.Left;
        (int X, int Y)? at = null;
        foreach (var w in words)
        {
            if (Enum.TryParse<MouseButton>(w, ignoreCase: true, out var b) && !char.IsDigit(w[0])) button = b;
            else at = Point(w) ?? throw new FormatException($"'{w}' is not a button or X,Y");
        }
        return (button, at);
    }

    private static (int X, int Y)? Point(string s)
    {
        var parts = s.Replace(" ", "").Split(',');
        return parts.Length == 2
               && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
               && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            ? (x, y) : null;
    }

    private static int Duration(string s)
    {
        var t = s.Trim().ToLowerInvariant();
        double factor = 1;
        if (t.EndsWith("ms")) t = t[..^2];
        else if (t.EndsWith('s')) { t = t[..^1]; factor = 1000; }
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0)
            throw new FormatException("write 'wait 500' (ms) or 'wait 1.5s'");
        return (int)Math.Round(v * factor);
    }

    private static string KeyName(string k) =>
        KeyNames.TryGetVk(k, out var vk) || KeyNames.TryGetVk(char.ToUpperInvariant(k[0]) + k[1..].ToLowerInvariant(), out vk)
            ? KeyNames.GetName(vk)
            : throw new FormatException($"unknown key '{k}'");

    /// <summary>Steps as script text (paths become one move to their end point).</summary>
    public static string Format(IEnumerable<MacroStep> steps, Func<string, string?>? macroName = null)
    {
        var sb = new StringBuilder();
        foreach (var s in steps)
        {
            var line = s switch
            {
                MouseClickStep c => c.Action switch
                {
                    ButtonAction.Click => "click",
                    ButtonAction.DoubleClick => "double",
                    ButtonAction.Down => "mouse down",
                    _ => "mouse up",
                } + (c.Button == MouseButton.Left && c.Action is ButtonAction.Click or ButtonAction.DoubleClick ? "" : " " + c.Button.ToString().ToLowerInvariant())
                  + (c.X.HasValue && c.Y.HasValue ? $" {c.X},{c.Y}" : ""),
                MouseMoveStep m => $"move {m.X},{m.Y}",
                MousePathStep p when p.Points.Count > 0 => $"move {p.Points[^1].X},{p.Points[^1].Y}",
                KeyStep k => k.Action switch { KeyAction.Down => "key down ", KeyAction.Up => "key up ", _ => "key " } + k.Key,
                TextStep t => "type " + t.Text.Replace("\r", "").Replace("\n", " "),
                WaitStep w => $"wait {w.Ms}",
                ScrollStep sc => $"scroll {sc.Delta / 120}",
                RunMacroStep r => (r.Wait ? "run " : "start ") + (macroName?.Invoke(r.MacroId) ?? r.MacroName),
                ControlStep cs => cs.Action switch
                {
                    ControlAction.StopMacro => "stop",
                    ControlAction.StopIf => "stop if " + cs.Target,
                    ControlAction.StartIf => "start if " + cs.Target,
                    _ => "stop " + (macroName?.Invoke(cs.Target) ?? cs.TargetName),
                },
                _ => "# " + s.Describe(),
            };
            sb.AppendLine(line);
        }
        return sb.ToString().TrimEnd();
    }
}
