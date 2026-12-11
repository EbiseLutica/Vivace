namespace Vivace.Cli;

/// <summary>
/// .env を読み、まだ設定されていない環境変数だけを設定する。ファイルがなければ何もしない。値は表示しない。
/// </summary>
public static class DotEnvLoader
{
    /// <summary>カレントの .env を、現在のプロセスの環境変数に読み込む。</summary>
    /// <param name="path">.env のパス。</param>
    public static void LoadInto(string path) => Load(path, Environment.GetEnvironmentVariable, Environment.SetEnvironmentVariable);

    /// <summary>
    /// .env を読み、<paramref name="get"/> で値のない KEY だけを <paramref name="set"/> で設定する。既存の環境変数は上書きしない。
    /// </summary>
    /// <param name="path">.env のパス。ファイルがなければ何もしない。</param>
    /// <param name="get">環境変数を読む関数（値がなければ null）。</param>
    /// <param name="set">環境変数を設定する関数。</param>
    public static void Load(string path, Func<string, string?> get, Action<string, string> set)
    {
        if (!File.Exists(path))
        {
            return;
        }

        foreach (var entry in DotEnvParser.Parse(File.ReadAllText(path)))
        {
            if (get(entry.Key) is null)
            {
                set(entry.Key, entry.Value);
            }
        }
    }
}
