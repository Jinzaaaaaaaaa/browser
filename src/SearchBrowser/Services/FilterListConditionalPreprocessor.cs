using System.IO;
using System.Text;

namespace SearchBrowser.Services;

internal static class FilterListConditionalPreprocessor
{
    private static readonly IReadOnlyDictionary<string, bool> Conditions = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
    {
        ["ext_ublock"] = true,
        ["ext_devbuild"] = false,
        ["env_devbuild"] = false,
        ["env_chromium"] = true,
        ["env_edge"] = false,
        ["env_firefox"] = false,
        ["env_legacy"] = false,
        ["env_safari"] = false,
        ["cap_html_filtering"] = false,
        ["cap_user_stylesheet"] = true,
        ["false"] = false,
        ["ext_abp"] = false,
        ["adguard"] = false,
        ["adguard_app_android"] = false,
        ["adguard_app_ios"] = false,
        ["adguard_app_mac"] = false,
        ["adguard_app_windows"] = false,
        ["adguard_ext_android_cb"] = false,
        ["adguard_ext_chromium"] = true,
        ["adguard_ext_edge"] = false,
        ["adguard_ext_firefox"] = false,
        ["adguard_ext_opera"] = true,
        ["adguard_ext_safari"] = false
    };

    public static string Process(string text)
    {
        var output = new StringBuilder(text.Length);
        var stack = new Stack<ConditionalFrame>();
        bool active = true;

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var directive = line.Trim();
            if (directive.StartsWith("!#if ", StringComparison.OrdinalIgnoreCase))
            {
                if (stack.Count >= 32)
                    throw new InvalidDataException("Filter list conditional nesting exceeds 32 levels.");

                var parentActive = active;
                var condition = Evaluate(directive[5..].Trim());
                stack.Push(new ConditionalFrame(parentActive, condition));
                active = parentActive && condition != false;
                continue;
            }

            if (directive.Equals("!#else", StringComparison.OrdinalIgnoreCase))
            {
                if (stack.TryPeek(out var frame) && !frame.HasElse)
                {
                    stack.Pop();
                    frame = frame with { HasElse = true };
                    stack.Push(frame);
                    active = frame.ParentActive && frame.Condition != true;
                }
                continue;
            }

            if (directive.Equals("!#endif", StringComparison.OrdinalIgnoreCase))
            {
                if (stack.TryPop(out var frame))
                    active = frame.ParentActive;
                continue;
            }

            if (active)
                output.AppendLine(line);
        }

        if (stack.Count > 0)
            throw new InvalidDataException("Filter list has an unterminated !#if block.");

        return output.ToString();
    }

    private static bool? Evaluate(string expression)
    {
        bool? anyTrue = false;
        foreach (var alternative in expression.Split("||", StringSplitOptions.TrimEntries))
        {
            bool? allTrue = true;
            foreach (var rawToken in alternative.Split("&&", StringSplitOptions.TrimEntries))
            {
                var token = rawToken.Trim().Trim('(', ')');
                bool negate = false;
                while (token.StartsWith('!'))
                {
                    negate = !negate;
                    token = token[1..].Trim();
                }

                bool? value = Conditions.TryGetValue(token, out var known) ? known : null;
                if (negate && value.HasValue)
                    value = !value.Value;

                allTrue = allTrue == false || value == false
                    ? false
                    : allTrue == true && value == true
                        ? true
                        : null;
                if (allTrue == false)
                    break;
            }

            anyTrue = anyTrue == true || allTrue == true
                ? true
                : anyTrue == false && allTrue == false
                    ? false
                    : null;
            if (anyTrue == true)
                return true;
        }

        return anyTrue;
    }

    private sealed record ConditionalFrame(bool ParentActive, bool? Condition, bool HasElse = false);
}
