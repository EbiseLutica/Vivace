using System.Text.Json;
using System.Text.RegularExpressions;
using Vivace.Core;
using Vivace.Core.Domain;
using Vivace.Core.Events;

namespace Vivace.Cli;

/// <summary>
/// 標準入力の1行を、到着（notification.arrived）の投入の要求にする。書式は「種類 ペルソナ 送り主 [本文]」。種類は mention、dm、follow のどれか。
/// </summary>
public static partial class ConsoleInputParser
{
    /// <summary>書式の説明。起動時に1行で書く。</summary>
    public const string Usage = "標準入力は1行1件: mention|dm|follow <ペルソナ> <送り主> [本文]";

    /// <summary>行の形（種類、ペルソナ、送り主、省略できる本文）。本文は前の空白を除き、末尾の空白は含めない。</summary>
    [GeneratedRegex(@"^\s*(?<kind>\S+)\s+(?<persona>\S+)\s+(?<sender>\S+)(?:\s+(?<body>.*?))?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex LinePattern();

    /// <summary>
    /// 1行を読む。書式が通れば、ペルソナの受信箱に入る到着の要求を返す。時刻は省略（投入したときの時刻）、発生元はこのチャンネル。
    /// </summary>
    /// <param name="line">標準入力の1行（空の行は呼び出し側で読み飛ばす）。</param>
    public static ConsoleInputResult Parse(string line)
    {
        var match = LinePattern().Match(line);
        if (!match.Success)
        {
            return ConsoleInputResult.Invalid(Usage);
        }

        var kind = match.Groups["kind"].Value;
        var sender = match.Groups["sender"].Value;
        var body = match.Groups["body"].Success ? match.Groups["body"].Value : null;
        var shape = KindShape(kind);
        if (shape is null)
        {
            return ConsoleInputResult.Invalid($"種類は mention、dm、follow のどれか（{kind}）");
        }

        if (shape.Value.NeedsBody && string.IsNullOrEmpty(body))
        {
            return ConsoleInputResult.Invalid("本文がない");
        }

        if (!shape.Value.NeedsBody && body is not null)
        {
            return ConsoleInputResult.Invalid("follow には本文を付けない");
        }

        var item = new InboxItem(
            0,
            ConsoleChannel.ChannelKind,
            shape.Value.Kind,
            kind,
            new Sender(sender, sender, null),
            shape.Value.Audience,
            null,
            body,
            [],
            [],
            null,
            null,
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["line"] = line.Trim() }));
        var request = InjectRequest.NotificationArrived(new PersonaDefId(match.Groups["persona"].Value), item, Origin.FromChannel(ConsoleChannel.ChannelKind));
        return ConsoleInputResult.Accept(request);
    }

    /// <summary>種類ごとの、受信箱のアイテムの形。知らない種類は null。</summary>
    /// <param name="kind">行の種類の語。</param>
    private static (InboxKind Kind, Audience Audience, bool NeedsBody)? KindShape(string kind) => kind switch
    {
        "mention" => (InboxKind.Message, Audience.Public, true),
        "dm" => (InboxKind.Message, Audience.Dm, true),
        "follow" => (InboxKind.Follow, Audience.Public, false),
        _ => null,
    };
}
