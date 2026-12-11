namespace Vivace.Cli;

/// <summary>
/// .env の中身を解く。1行1件の KEY=値。空行と # で始まる行は無視し、KEY の前後の空白は除く。
/// 値の前後が同じ引用符（" か '）で囲まれていれば、その引用符を外す。= のない行と、KEY が空の行も無視する。
/// </summary>
public static class DotEnvParser
{
    /// <summary>.env の中身を、書かれた順の KEY と値の組にする。</summary>
    /// <param name="text">.env の中身（改行は LF か CRLF）。</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Parse(string text)
    {
        var entries = new List<KeyValuePair<string, string>>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            entries.Add(new KeyValuePair<string, string>(key, Unquote(line[(separator + 1)..].Trim())));
        }

        return entries;
    }

    /// <summary>値の前後が同じ引用符で囲まれていれば、外す。そうでなければそのまま。</summary>
    /// <param name="value">前後の空白を除いた値。</param>
    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
        {
            return value[1..^1];
        }

        return value;
    }
}
