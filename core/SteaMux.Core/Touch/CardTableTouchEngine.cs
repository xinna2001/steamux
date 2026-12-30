namespace SteaMux.Core.Touch;

public readonly record struct TouchPoint(float X, float Y);

public readonly record struct TouchRect(float X, float Y, float Width, float Height)
{
    public bool Contains(TouchPoint p) =>
        p.X >= X && p.X <= X + Width && p.Y >= Y && p.Y <= Y + Height;

    public TouchRect ExpandToMinimumHitSize(float minSizePt, TouchRect safeViewport)
    {
        var newW = Math.Max(Width, minSizePt);
        var newH = Math.Max(Height, minSizePt);
        var newX = X - (newW - Width) * 0.5f;
        var newY = Y - (newH - Height) * 0.5f;

        newX = Math.Clamp(newX, safeViewport.X, Math.Max(safeViewport.X, safeViewport.X + safeViewport.Width - newW));
        newY = Math.Clamp(newY, safeViewport.Y, Math.Max(safeViewport.Y, safeViewport.Y + safeViewport.Height - newH));
        return new TouchRect(newX, newY, newW, newH);
    }
}

public sealed record HandCardView(
    string CardInstanceId,
    string Title,
    int EnergyCost,
    bool RequiresEnemyTarget,
    TouchRect HitBox);

public sealed record CombatTargetView(
    string TargetId,
    string Name,
    bool IsAlive,
    TouchRect HitBox);

public enum CardTouchOutcomeKind
{
    None,
    CardRaisedForPreview,
    CardPreviewDismissedSafely,
    CardAimingInProgress,
    CardDragInPlayZone,
    CardCommittedToPlay,
    CardReturnedToHandCancelled,
    CardInspectModalOpened,
    InspectModalClosedSafely,
    DeckScrollLockedVertically,
    EndTurnClicked,
}

public sealed record CardTouchDecision(
    CardTouchOutcomeKind Kind,
    string? CardInstanceId = null,
    string? TargetId = null,
    bool ConsumedUnderlyingClick = false,
    string Reason = "");

/// <summary>
/// Reusable Genre Kit #1: Card / Turn-Based Direct-Touch State Machine (extracted from STS2 mobile behavior).
/// Built-in to SteaMux runtime host — ALWAYS active regardless of whether Workshop/Nexus mods are enabled or disabled.
/// </summary>
public sealed class CardTableTouchEngine
{
    public const double TapMaxSeconds = 0.50;
    public const float TapMaxDriftPt = 32.0f;
    public const double LongPressInspectSeconds = 0.50;
    public const float LongPressMaxDriftPt = 20.0f;
    public const float MinHitTargetPt = 44.0f;

    public string? RaisedCardId { get; private set; }
    public string? InspectModalCardId { get; private set; }
    public string? DraggingCardId { get; private set; }
    public bool IsScrollLockedInGrid { get; private set; }
    public int InspectOpenCount { get; private set; }

    private bool _fingerDown;
    private int _activeFingerId = -1;
    private TouchPoint _downPos;
    private TouchPoint _lastPos;
    private double _downTimestampSec;
    private float _maxDriftPt;
    private bool _startedOnCard;
    private bool _consumedAsDismissalOnDown;

    public void CancelActiveGestureOnInterrupt()
    {
        _fingerDown = false;
        _activeFingerId = -1;
        DraggingCardId = null;
        IsScrollLockedInGrid = false;
        _consumedAsDismissalOnDown = false;
    }

    public CardTouchDecision OnTouchDown(
        int fingerId,
        TouchPoint pos,
        double timestampSec,
        IReadOnlyList<HandCardView> handCards,
        TouchRect? activeTooltipBounds,
        TouchRect endTurnButton,
        TouchRect safeViewport)
    {
        if (InspectModalCardId is not null)
        {
            InspectModalCardId = null;
            _consumedAsDismissalOnDown = true;
            _fingerDown = true;
            _activeFingerId = fingerId;
            _downPos = _lastPos = pos;
            _downTimestampSec = timestampSec;
            _maxDriftPt = 0f;
            return new CardTouchDecision(
                CardTouchOutcomeKind.InspectModalClosedSafely,
                ConsumedUnderlyingClick: true,
                Reason: "关闭升级详情弹窗并拦截点击穿透");
        }

        _fingerDown = true;
        _activeFingerId = fingerId;
        _downPos = _lastPos = pos;
        _downTimestampSec = timestampSec;
        _maxDriftPt = 0f;
        _consumedAsDismissalOnDown = false;
        IsScrollLockedInGrid = false;

        // Topmost card hit check (reverse order so overlapping right-hand cards win cleanly)
        HandCardView? hitCard = null;
        for (var i = handCards.Count - 1; i >= 0; i--)
        {
            var expanded = handCards[i].HitBox.ExpandToMinimumHitSize(MinHitTargetPt, safeViewport);
            if (expanded.Contains(pos))
            {
                hitCard = handCards[i];
                break;
            }
        }

        if (hitCard is not null)
        {
            _startedOnCard = true;
            DraggingCardId = hitCard.CardInstanceId;
            return new CardTouchDecision(CardTouchOutcomeKind.None, CardInstanceId: hitCard.CardInstanceId);
        }

        _startedOnCard = false;
        DraggingCardId = null;

        // CRITICAL SAFETY GUARD: If a card is currently raised for preview (or its keyword tooltip covers End Turn),
        // tapping outside MUST ONLY dismiss the preview and NEVER press End Turn or controls underneath!
        var tooltipCoversEndTurn = activeTooltipBounds is { } tip &&
                                   tip.ExpandToMinimumHitSize(MinHitTargetPt, safeViewport).Contains(pos) &&
                                   endTurnButton.ExpandToMinimumHitSize(MinHitTargetPt, safeViewport).Contains(pos);
        if (RaisedCardId is not null || tooltipCoversEndTurn)
        {
            var dismissed = RaisedCardId;
            RaisedCardId = null;
            _consumedAsDismissalOnDown = true;
            return new CardTouchDecision(
                CardTouchOutcomeKind.CardPreviewDismissedSafely,
                CardInstanceId: dismissed,
                ConsumedUnderlyingClick: true,
                Reason: "收起抬牌预览，严格拦截误触结束回合或底层按钮");
        }

        return new CardTouchDecision(CardTouchOutcomeKind.None);
    }

    public CardTouchDecision OnTouchMove(
        int fingerId,
        TouchPoint pos,
        double timestampSec,
        float playZoneMaxY,
        bool isInsideScrollableDeckGrid,
        IReadOnlyList<HandCardView> handCards)
    {
        if (!_fingerDown || fingerId != _activeFingerId)
        {
            return new CardTouchDecision(CardTouchOutcomeKind.None);
        }

        _lastPos = pos;
        var dx = pos.X - _downPos.X;
        var dy = pos.Y - _downPos.Y;
        var dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist > _maxDriftPt) _maxDriftPt = dist;

        if (_consumedAsDismissalOnDown)
        {
            return new CardTouchDecision(CardTouchOutcomeKind.None, ConsumedUnderlyingClick: true);
        }

        // Scroll vs Drag disambiguation in Deck / Discard / Library grid
        if (isInsideScrollableDeckGrid && !IsScrollLockedInGrid && MathF.Abs(dy) >= 14f && MathF.Abs(dy) > MathF.Abs(dx) * 1.25f)
        {
            IsScrollLockedInGrid = true;
            DraggingCardId = null;
            return new CardTouchDecision(
                CardTouchOutcomeKind.DeckScrollLockedVertically,
                ConsumedUnderlyingClick: true,
                Reason: "识别为牌库纵向翻页，已屏蔽误拖选卡牌");
        }

        // Long-press >= 500ms while stationary opens full card inspect & upgrade view
        if (_startedOnCard &&
            DraggingCardId is not null &&
            _maxDriftPt <= LongPressMaxDriftPt &&
            (timestampSec - _downTimestampSec) >= LongPressInspectSeconds)
        {
            var inspected = DraggingCardId;
            InspectModalCardId = inspected;
            RaisedCardId = null;
            DraggingCardId = null;
            _startedOnCard = false;
            InspectOpenCount++;
            return new CardTouchDecision(
                CardTouchOutcomeKind.CardInspectModalOpened,
                CardInstanceId: inspected,
                ConsumedUnderlyingClick: true,
                Reason: "长按 >=0.5s 打开卡牌升级与完整词条检视");
        }

        if (_startedOnCard && DraggingCardId is not null && _maxDriftPt > TapMaxDriftPt)
        {
            var card = handCards.FirstOrDefault(c => c.CardInstanceId == DraggingCardId);
            if (card is not null && pos.Y <= playZoneMaxY)
            {
                return new CardTouchDecision(
                    card.RequiresEnemyTarget ? CardTouchOutcomeKind.CardAimingInProgress : CardTouchOutcomeKind.CardDragInPlayZone,
                    CardInstanceId: card.CardInstanceId);
            }
        }

        return new CardTouchDecision(CardTouchOutcomeKind.None, CardInstanceId: DraggingCardId);
    }

    public CardTouchDecision OnTouchUp(
        int fingerId,
        TouchPoint pos,
        double timestampSec,
        int currentPlayerEnergy,
        float playZoneMaxY,
        IReadOnlyList<HandCardView> handCards,
        IReadOnlyList<CombatTargetView> targets,
        TouchRect endTurnButton,
        TouchRect safeViewport)
    {
        if (!_fingerDown || fingerId != _activeFingerId)
        {
            return new CardTouchDecision(CardTouchOutcomeKind.None);
        }

        _fingerDown = false;
        _activeFingerId = -1;
        _lastPos = pos;

        var dx = pos.X - _downPos.X;
        var dy = pos.Y - _downPos.Y;
        var dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist > _maxDriftPt) _maxDriftPt = dist;
        var elapsed = timestampSec - _downTimestampSec;

        if (_consumedAsDismissalOnDown)
        {
            _consumedAsDismissalOnDown = false;
            return new CardTouchDecision(CardTouchOutcomeKind.CardPreviewDismissedSafely, ConsumedUnderlyingClick: true);
        }

        if (IsScrollLockedInGrid)
        {
            IsScrollLockedInGrid = false;
            return new CardTouchDecision(CardTouchOutcomeKind.DeckScrollLockedVertically, ConsumedUnderlyingClick: true);
        }

        if (_startedOnCard && DraggingCardId is not null)
        {
            var cardId = DraggingCardId;
            DraggingCardId = null;
            _startedOnCard = false;
            var card = handCards.FirstOrDefault(c => c.CardInstanceId == cardId);
            if (card is null)
            {
                return new CardTouchDecision(CardTouchOutcomeKind.CardReturnedToHandCancelled, cardId, Reason: "卡牌状态已变更，安全退回");
            }

            // Long press released right at >= 0.5s threshold before move event fired
            if (_maxDriftPt <= LongPressMaxDriftPt && elapsed >= LongPressInspectSeconds)
            {
                InspectModalCardId = card.CardInstanceId;
                RaisedCardId = null;
                InspectOpenCount++;
                return new CardTouchDecision(
                    CardTouchOutcomeKind.CardInspectModalOpened,
                    CardInstanceId: card.CardInstanceId,
                    ConsumedUnderlyingClick: true,
                    Reason: "长按打开卡牌升级检视");
            }

            // Quick Tap (<500ms & <32pt): Raise upright in hand to read keywords — NEVER play!
            if (elapsed < TapMaxSeconds && _maxDriftPt <= TapMaxDriftPt)
            {
                if (RaisedCardId == card.CardInstanceId)
                {
                    RaisedCardId = null;
                    return new CardTouchDecision(
                        CardTouchOutcomeKind.CardPreviewDismissedSafely,
                        CardInstanceId: card.CardInstanceId,
                        ConsumedUnderlyingClick: true,
                        Reason: "再次轻点同一张牌，收起预览且不出牌");
                }

                RaisedCardId = card.CardInstanceId;
                return new CardTouchDecision(
                    CardTouchOutcomeKind.CardRaisedForPreview,
                    CardInstanceId: card.CardInstanceId,
                    ConsumedUnderlyingClick: true,
                    Reason: "轻点仅抬起放大查看词条，绝不误出牌");
            }

            // Dragged below play zone -> cancel & return to hand cleanly
            if (pos.Y > playZoneMaxY)
            {
                RaisedCardId = null;
                return new CardTouchDecision(
                    CardTouchOutcomeKind.CardReturnedToHandCancelled,
                    CardInstanceId: card.CardInstanceId,
                    ConsumedUnderlyingClick: true,
                    Reason: "在出牌线下方松手，卡牌无损退回手牌");
            }

            if (currentPlayerEnergy < card.EnergyCost)
            {
                RaisedCardId = null;
                return new CardTouchDecision(
                    CardTouchOutcomeKind.CardReturnedToHandCancelled,
                    CardInstanceId: card.CardInstanceId,
                    ConsumedUnderlyingClick: true,
                    Reason: "当前能量不足，卡牌无损退回手牌");
            }

            if (card.RequiresEnemyTarget)
            {
                var hitTarget = targets.FirstOrDefault(t =>
                    t.IsAlive && t.HitBox.ExpandToMinimumHitSize(MinHitTargetPt, safeViewport).Contains(pos));
                if (hitTarget is null)
                {
                    RaisedCardId = null;
                    return new CardTouchDecision(
                        CardTouchOutcomeKind.CardReturnedToHandCancelled,
                        CardInstanceId: card.CardInstanceId,
                        ConsumedUnderlyingClick: true,
                        Reason: "未指向存活目标松手，攻击牌无损退回手牌");
                }

                RaisedCardId = null;
                return new CardTouchDecision(
                    CardTouchOutcomeKind.CardCommittedToPlay,
                    CardInstanceId: card.CardInstanceId,
                    TargetId: hitTarget.TargetId,
                    ConsumedUnderlyingClick: true,
                    Reason: $"已瞄准 {hitTarget.Name} 打出《{card.Title}》");
            }

            RaisedCardId = null;
            return new CardTouchDecision(
                CardTouchOutcomeKind.CardCommittedToPlay,
                CardInstanceId: card.CardInstanceId,
                ConsumedUnderlyingClick: true,
                Reason: $"已越过出牌线打出《{card.Title}》");
        }

        // Non-card tap: check expanded End Turn button only when no preview dismissal occurred
        var expandedEndTurn = endTurnButton.ExpandToMinimumHitSize(MinHitTargetPt, safeViewport);
        if (elapsed < TapMaxSeconds && _maxDriftPt <= TapMaxDriftPt && expandedEndTurn.Contains(pos))
        {
            return new CardTouchDecision(CardTouchOutcomeKind.EndTurnClicked, ConsumedUnderlyingClick: true, Reason: "点击结束回合");
        }

        return new CardTouchDecision(CardTouchOutcomeKind.None);
    }
}

public sealed record ShopOfferSnapshot(
    string OfferId,
    string DisplayName,
    int UnitPrice,
    int AvailableStock,
    bool RequiresInventorySlot);

public enum ShopPurchaseGuardStatus
{
    PreviewSelectedNoCharge,
    SelectionCancelled,
    RejectedNoActiveSelection,
    RejectedDuplicateSubmission,
    RejectedOfferChangedOrSoldOut,
    RejectedInsufficientFunds,
    RejectedInventoryFull,
    AuthorizedDelegateToGame,
}

public sealed record ShopPurchaseGuardResult(
    ShopPurchaseGuardStatus Status,
    string? OfferId,
    int Quantity,
    int TotalPrice,
    string Message);

/// <summary>
/// Cross-game reusable 2-step Shop Confirmation Guard (shared across Slay the Spire 2, Stardew Valley, and Brotato).
/// UI state (inspect -> confirm -> cancel -> anti-double-tap) is 100% shared; pricing, stock, and wallet settlement stay in each game.
/// </summary>
public sealed class TwoStepShopPurchaseGuard
{
    public ShopOfferSnapshot? PreviewedOffer { get; private set; }
    private string? _lastCommittedToken;

    public ShopPurchaseGuardResult TapOfferToPreview(ShopOfferSnapshot offer)
    {
        PreviewedOffer = offer;
        _lastCommittedToken = null;
        return new ShopPurchaseGuardResult(
            ShopPurchaseGuardStatus.PreviewSelectedNoCharge,
            offer.OfferId,
            1,
            offer.UnitPrice,
            $"已选中《{offer.DisplayName}》（单价 {offer.UnitPrice}），请再次点击确认购买");
    }

    public ShopPurchaseGuardResult CancelPreview()
    {
        var prev = PreviewedOffer?.OfferId;
        PreviewedOffer = null;
        _lastCommittedToken = null;
        return new ShopPurchaseGuardResult(ShopPurchaseGuardStatus.SelectionCancelled, prev, 0, 0, "已取消商品预览，未扣款");
    }

    public ShopPurchaseGuardResult ConfirmPurchase(
        ShopOfferSnapshot? liveGameOfferNow,
        int quantity,
        int livePlayerCurrency,
        int liveFreeInventorySlots,
        string submissionToken)
    {
        if (PreviewedOffer is null)
        {
            return new ShopPurchaseGuardResult(ShopPurchaseGuardStatus.RejectedNoActiveSelection, null, 0, 0, "请先点选商品查看价格后再确认");
        }

        if (!string.IsNullOrEmpty(submissionToken) && _lastCommittedToken == submissionToken)
        {
            return new ShopPurchaseGuardResult(ShopPurchaseGuardStatus.RejectedDuplicateSubmission, PreviewedOffer.OfferId, 0, 0, "已拦截重复连点提交");
        }

        var qty = Math.Max(1, quantity);
        if (liveGameOfferNow is null ||
            liveGameOfferNow.OfferId != PreviewedOffer.OfferId ||
            liveGameOfferNow.UnitPrice != PreviewedOffer.UnitPrice ||
            liveGameOfferNow.AvailableStock < qty)
        {
            PreviewedOffer = null;
            return new ShopPurchaseGuardResult(ShopPurchaseGuardStatus.RejectedOfferChangedOrSoldOut, liveGameOfferNow?.OfferId, 0, 0, "商品已售罄或价格已变动，已取消扣款");
        }

        var total = checked(liveGameOfferNow.UnitPrice * qty);
        if (livePlayerCurrency < total)
        {
            return new ShopPurchaseGuardResult(ShopPurchaseGuardStatus.RejectedInsufficientFunds, liveGameOfferNow.OfferId, 0, total, "金币不足，未扣款");
        }

        if (liveGameOfferNow.RequiresInventorySlot && liveFreeInventorySlots <= 0)
        {
            return new ShopPurchaseGuardResult(ShopPurchaseGuardStatus.RejectedInventoryFull, liveGameOfferNow.OfferId, 0, total, "背包空位不足，未扣款");
        }

        _lastCommittedToken = submissionToken;
        var committedId = liveGameOfferNow.OfferId;
        PreviewedOffer = null;
        return new ShopPurchaseGuardResult(
            ShopPurchaseGuardStatus.AuthorizedDelegateToGame,
            committedId,
            qty,
            total,
            $"校验通过，交由原游戏执行扣款 {total} 并派发《{liveGameOfferNow.DisplayName}》×{qty}");
    }
}
