using System.Text.Json;
using System.Text.RegularExpressions;
using Vivace.Core;
using Vivace.Core.Decision;
using Vivace.Core.Definitions;
using Vivace.Core.Definitions.Model;
using Vivace.Core.Domain;
using Vivace.Core.Domain.State;
using Vivace.Core.Events;
using Vivace.Core.Events.Guards;
using Vivace.Core.Events.Payloads;
using Vivace.Core.Randomness;
using Vivace.Core.Routes;
using Vivace.Tests.Definitions;
using Vivace.Tests.Support;
using Vivace.Testing;

namespace Vivace.Tests.Decision;

/// <summary>
/// 自由時間の受信箱を見る候補。ほかの行動と核行動の移動を0の重みにして、受信箱を見る行動だけが重みを持つ状態で、Decider の選択を確かめる。
/// </summary>
public class InboxFreeTimeTests
{
    /// <summary>決定を引き直す回数（乱数の位置を変える）。</summary>
    private const int Positions = 40;

    /// <summary>組み込みの受信箱を見る行動の ID。</summary>
    private const string InboxAction = "core.check_inbox";

    /// <summary>組み込みの次の予定の場所へ向かう行動の ID。</summary>
    private const string GoToNextAction = "core.go_to_next";

    /// <summary>未読がないときも、受信箱を見る行動は普通の候補として選ばれる（重みが正なら、ほかが0でも選ばれる）。</summary>
    [Fact]
    public void ChosenInFreeTimeWithoutUnreadItems()
    {
        var context = ContextFor(OnlyInboxWeighs());
        var state = FreeDay(context);

        var chosen = Choices(context, state, catchingUp: false);

        Assert.All(chosen, id => Assert.Equal(InboxAction, id));
    }

    /// <summary>未読があれば、受信箱を見る行動は、ほかが0の状態でも選ばれる（未読の倍率は正のまま）。</summary>
    [Fact]
    public void ChosenInFreeTimeWhenItemsAreUnread()
    {
        var context = ContextFor(OnlyInboxWeighs());
        var state = WithUnread(FreeDay(context), context, 2);

        var chosen = Choices(context, state, catchingUp: false);

        Assert.All(chosen, id => Assert.Equal(InboxAction, id));
    }

    /// <summary>追いつきの最中は、受信箱を見る行動を選ばない（重みが 0）。ほかが0なので、次の予定の場所へ向かう行動になる。</summary>
    [Fact]
    public void NeverChosenWhileCatchingUp()
    {
        var context = ContextFor(OnlyInboxWeighs());
        var state = WithUnread(FreeDay(context), context, 2);

        var chosen = Choices(context, state, catchingUp: true);

        Assert.DoesNotContain(InboxAction, chosen);
    }

    /// <summary>テスト用の町の行動の重みを、受信箱を見る行動だけ 1.0 にして、ほかと次の予定の場所へ向かう行動を 0 にした定義。</summary>
    private static DefinitionPack OnlyInboxWeighs()
    {
        var files = TestWorld.Files().ToList();
        var index = files.FindIndex(file => file.Path == "actions/actions.toml");
        var text = Regex.Replace(files[index].Text, @"^weight = .*\r?\n", string.Empty, RegexOptions.Multiline)
            .Replace("[[action]]", "[[action]]\nweight = 0.0", StringComparison.Ordinal);
        files[index] = files[index] with { Text = text };
        var definitions = DefinitionLoader.LoadFiles(files).Definitions ?? throw new InvalidOperationException("定義が読めません。");
        return definitions with
        {
            Actions = definitions.Actions
                .SetItem(GoToNextAction, definitions.Actions[GoToNextAction] with { Weight = 0.0 })
                .SetItem(InboxAction, definitions.Actions[InboxAction] with { Weight = 1.0 }),
        };
    }

    /// <summary>定義から規則のコンテキストを作る。</summary>
    private static RuleContext ContextFor(DefinitionPack definitions) => new(definitions, RouteCache.Create(definitions));

    /// <summary>太郎が家にいて、3 時間の自由時間のプランを持つ状態。</summary>
    private static SimState FreeDay(RuleContext context)
    {
        var state = new EventApplier(context).Apply(Fixture.Empty(), Fixture.Event(1, Fixture.Now, EventTypes.WorldCreated, new WorldCreatedPayload(TestWorld.DefId, 42), null)).State;
        state = new EventApplier(context).Apply(state, Fixture.Event(2, Fixture.Now, EventTypes.PersonaCreated, new PersonaCreatedPayload(new PersonaDefId("taro"), new PlaceId("taro_room")), null)).State;
        var plan = new DayPlan(
            1,
            Fixture.Now,
            Fixture.Now.AddHours(3),
            Fixture.Now.AddHours(3),
            PlanSource.Fallback,
            [new PlanBlock(null, BlockKind.Free, Fixture.Now, Fixture.Now.AddHours(3), null, null, PhonePolicy.Closed, null, [], PartnerAbsentPolicy.Continue)],
            null);
        var committed = Fixture.Event(10, Fixture.Now, EventTypes.PlanCommitted, new PlanCommittedPayload(plan), Fixture.Taro, new Guard([new PlanVersionCheck(0)], RejectAction.Drop));
        return new EventApplier(context).Apply(state, committed).State;
    }

    /// <summary>太郎の受信箱に、件数の未読の話しかけを入れた状態。</summary>
    private static SimState WithUnread(SimState state, RuleContext context, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var item = new InboxItem(0, Scenario.ChannelKind, InboxKind.Message, "mention", new Sender("花子", "花子", null), Audience.Public, null, "こんにちは", [], [], null, null, null,
                JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["line"] = "mention" }));
            var arrived = Fixture.Event(20 + i, Fixture.Now, EventTypes.NotificationArrived, new NotificationArrivedPayload(new PersonaDefId("taro"), item), null);
            state = new EventApplier(context).Apply(state, arrived).State;
        }

        return state;
    }

    /// <summary>乱数の位置を変えて、Decider が選んだ行動の ID を集める。</summary>
    private static List<string> Choices(RuleContext context, SimState state, bool catchingUp)
    {
        var choices = new List<string>();
        for (ulong position = 0; position < Positions; position++)
        {
            var random = new SplitMixRandomSource().Open(state.Worlds[Fixture.World].Seed, Fixture.Taro.Value, "decide", position);
            var output = new UtilityDecider().Decide(new DecisionContext(state, Fixture.Taro, Fixture.Now, DecisionReason.Free, null, context, random, catchingUp));
            choices.Add(output.Payload.ActionId);
        }

        return choices;
    }
}
