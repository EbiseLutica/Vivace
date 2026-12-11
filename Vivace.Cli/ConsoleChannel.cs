using System.Globalization;
using System.Text.Json;
using Vivace.Core;
using Vivace.Core.Channels;
using Vivace.Core.Domain;
using Vivace.Core.Time;

namespace Vivace.Cli;

/// <summary>
/// 投稿、返信、フォローバックを標準出力に書くチャンネル（種類は console）。流れる出力の行と見分けられるよう、送信の行の形にする。
/// 操作の種類は post、reply、follow。ほかは送れない（送っていない失敗）。
/// </summary>
public sealed class ConsoleChannel(DisplayNames names, IReadOnlyDictionary<WorldId, TimeSpan> offsets, TextWriter output) : IChannel
{
    /// <summary>チャンネルの種類。</summary>
    public const string ChannelKind = "console";

    /// <inheritdoc />
    public string Kind => ChannelKind;

    /// <inheritdoc />
    public Task StartAsync(VivaceEngine engine, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// 操作を1行に書く。投稿は本文、返信は誰へ何と返したか、フォローバックは誰をフォローし返したか。送ったものとして返す。
    /// </summary>
    /// <param name="request">送る操作。本文は中身の "body"、返信先は "replyTo"、フォロー先は中身の "userId"。</param>
    /// <param name="ct">キャンセル（使わない）。</param>
    public Task<SendResult> SendAsync(OutboundRequest request, CancellationToken ct)
    {
        var text = request.Payload.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty;
        var who = names.Persona(request.Persona);
        var content = request.OperationKind switch
        {
            "post" => $"{who}: {text}",
            "reply" => $"{who} → {ReplyTarget(request.Payload)}: {text}",
            "follow" => $"{who}が{FollowTarget(request.Payload)}をフォローし返した",
            _ => null,
        };
        if (content is null)
        {
            return Task.FromResult<SendResult>(new SendResult.Failed($"未対応の操作: {request.OperationKind}", SurelyNotSent: true, RetryAfter: null));
        }

        var offset = names.WorldOf(request.Persona) is { } world && offsets.TryGetValue(world, out var found) ? found : TimeSpan.Zero;
        var (date, time) = LocalTimeHelper.ToLocal(request.At, offset);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{date:MM-dd} {time:HH:mm} [送信 {ChannelKind}] {content}"));
        return Task.FromResult<SendResult>(new SendResult.Sent($"{ChannelKind}-{request.Seq}"));
    }

    /// <summary>返信の宛先（中身の "replyTo"）。なければ空。</summary>
    /// <param name="payload">操作の中身。</param>
    private static string ReplyTarget(JsonElement payload) =>
        payload.TryGetProperty("replyTo", out var to) ? to.GetString() ?? string.Empty : string.Empty;

    /// <summary>フォローの相手（中身の "userId"）。なければ空。</summary>
    /// <param name="payload">操作の中身。</param>
    private static string FollowTarget(JsonElement payload) =>
        payload.TryGetProperty("userId", out var user) ? user.GetString() ?? string.Empty : string.Empty;
}
