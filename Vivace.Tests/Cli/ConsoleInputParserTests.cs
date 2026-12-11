using Vivace.Cli;
using Vivace.Core;
using Vivace.Core.Domain;
using Vivace.Core.Events;
using Vivace.Core.Events.Payloads;

namespace Vivace.Tests.Cli;

/// <summary>標準入力の1行の解析。正常な行は到着の要求になり、不正な行は理由を返す。</summary>
public class ConsoleInputParserTests
{
    /// <summary>メンションの行は、公開の会話のメッセージとして、ペルソナと送り主と本文を持つ到着の要求になる。</summary>
    [Fact]
    public void MentionLineBecomesPublicMessageArrival()
    {
        var request = Accepted("mention taro hanako こんにちは");

        Assert.Equal(EventTypes.NotificationArrived, request.EventType);
        Assert.Null(request.At);
        Assert.Equal(Origin.FromChannel("console"), request.Origin);
        var payload = Assert.IsType<NotificationArrivedPayload>(request.Payload);
        Assert.Equal(new PersonaDefId("taro"), payload.DefId);
        Assert.Equal("console", payload.Item.Channel);
        Assert.Equal(InboxKind.Message, payload.Item.Kind);
        Assert.Equal("mention", payload.Item.ChannelType);
        Assert.Equal(Audience.Public, payload.Item.Audience);
        Assert.Equal(new Sender("hanako", "hanako", null), payload.Item.Sender);
        Assert.Equal("こんにちは", payload.Item.Text);
        Assert.Equal(0, payload.Item.Seq);
    }

    /// <summary>DM の行は、DM の公開範囲のメッセージになる。</summary>
    [Fact]
    public void DmLineBecomesDmAudience()
    {
        var payload = Payload(Accepted("dm taro hanako 元気？"));

        Assert.Equal("dm", payload.Item.ChannelType);
        Assert.Equal(Audience.Dm, payload.Item.Audience);
        Assert.Equal(InboxKind.Message, payload.Item.Kind);
    }

    /// <summary>フォローの行は、本文なしのフォローになる。</summary>
    [Fact]
    public void FollowLineHasNoText()
    {
        var payload = Payload(Accepted("follow taro hanako"));

        Assert.Equal(InboxKind.Follow, payload.Item.Kind);
        Assert.Equal("follow", payload.Item.ChannelType);
        Assert.Null(payload.Item.Text);
    }

    /// <summary>送り主のあとに空白（スペースとタブ）だけがあるフォローは、本文がないものとして受け付ける。</summary>
    [Theory]
    [InlineData("follow taro hanako ")]
    [InlineData("follow taro hanako   ")]
    [InlineData("follow taro hanako\t")]
    public void FollowWithOnlyTrailingWhitespaceHasNoText(string line)
    {
        var payload = Payload(Accepted(line));

        Assert.Equal(InboxKind.Follow, payload.Item.Kind);
        Assert.Null(payload.Item.Text);
    }

    /// <summary>メンションは、送り主のあとが空白（タブを含む）だけなら、本文がないと拒否する。</summary>
    [Fact]
    public void MentionWithOnlyTrailingTabIsInvalid()
    {
        Assert.Equal("本文がない", ConsoleInputParser.Parse("mention taro hanako\t").Error);
    }

    /// <summary>本文は、送り主のあとの空白を除いた残りすべてになる（途中の空白は残す）。末尾の空白は含めない。</summary>
    [Fact]
    public void BodyKeepsInnerSpacesAndDropsTrailingSpaces()
    {
        var payload = Payload(Accepted("  mention   taro hanako  今日は  晴れ  "));

        Assert.Equal("今日は  晴れ", payload.Item.Text);
    }

    /// <summary>行の元の文字列（前後の空白を除く）を、チャンネルの中身として残す。</summary>
    [Fact]
    public void RawLineIsKeptAsChannelPayload()
    {
        var payload = Payload(Accepted("  mention taro hanako こんにちは  "));

        Assert.Equal("mention taro hanako こんにちは", payload.Item.Payload.GetProperty("line").GetString());
    }

    /// <summary>種類が知らないものなら、拒否して種類の一覧を理由にする。</summary>
    [Fact]
    public void UnknownKindIsInvalid()
    {
        var result = ConsoleInputParser.Parse("reply taro hanako こんにちは");

        Assert.Null(result.Request);
        Assert.Equal("種類は mention、dm、follow のどれか（reply）", result.Error);
    }

    /// <summary>種類の語は小文字だけを受け付け、大文字は知らない種類として拒否する。</summary>
    [Fact]
    public void UppercaseKindIsInvalid()
    {
        Assert.Equal("種類は mention、dm、follow のどれか（MENTION）", ConsoleInputParser.Parse("MENTION taro hanako こんにちは").Error);
    }

    /// <summary>全角の空白も区切りになる。</summary>
    [Fact]
    public void FullWidthSpaceSeparatesFields()
    {
        var payload = Payload(Accepted("mention　taro　hanako　こんにちは"));

        Assert.Equal(new PersonaDefId("taro"), payload.DefId);
        Assert.Equal("hanako", payload.Item.Sender.UserId);
        Assert.Equal("こんにちは", payload.Item.Text);
    }

    /// <summary>ペルソナか送り主が欠けていれば、書式の説明を理由にする。</summary>
    [Theory]
    [InlineData("mention")]
    [InlineData("mention taro")]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingFieldsAreInvalidWithUsage(string line)
    {
        var result = ConsoleInputParser.Parse(line);

        Assert.Null(result.Request);
        Assert.Equal(ConsoleInputParser.Usage, result.Error);
    }

    /// <summary>メンションと DM は、本文がなければ拒否する。</summary>
    [Theory]
    [InlineData("mention taro hanako   ")]
    [InlineData("dm taro hanako")]
    public void MessageWithoutBodyIsInvalid(string line)
    {
        Assert.Equal("本文がない", ConsoleInputParser.Parse(line).Error);
    }

    /// <summary>フォローに本文を付けたら、拒否する。</summary>
    [Fact]
    public void FollowWithBodyIsInvalid()
    {
        Assert.Equal("follow には本文を付けない", ConsoleInputParser.Parse("follow taro hanako 嬉しい").Error);
    }

    /// <summary>受け付けた行の要求を取り出す。受け付けなかったら失敗させる。</summary>
    /// <param name="line">標準入力の1行。</param>
    private static InjectRequest Accepted(string line)
    {
        var result = ConsoleInputParser.Parse(line);

        Assert.Null(result.Error);
        return result.Request!;
    }

    /// <summary>要求の中身を、到着のペイロードとして取り出す。</summary>
    /// <param name="request">到着の要求。</param>
    private static NotificationArrivedPayload Payload(InjectRequest request) => Assert.IsType<NotificationArrivedPayload>(request.Payload);
}
