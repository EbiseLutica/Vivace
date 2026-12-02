using Vivace.Core.Domain;

namespace Vivace.Core.Events.Payloads;

/// <summary>外からの通知の到着。受信箱に積む。</summary>
/// <param name="DefId">通知を受けるペルソナの定義 ID。</param>
/// <param name="Item">受信箱のアイテム。Seq は適用のときに入る。</param>
public sealed record NotificationArrivedPayload(PersonaDefId DefId, InboxItem Item) : EventPayload(1);
