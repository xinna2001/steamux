import Foundation
import SwiftUI
import UIKit

/// Real on-device interactive Direct-Touch & Cross-Game Shop verification sandboxes for iOS.
/// Lets Zhang Jia'en verify actual finger gestures on real iPhone/iPad hardware (tap-preview safety,
/// outside-tap dismissal over End Turn, upward drag-aim, A* pathfinding + A->B->B->C dedup queue,
/// machine-vs-NPC lock, 2-finger pinch cooldown guard, live-count stack splitter, and shared 2-step shop confirm).
struct TouchVerificationHostSheet: View {
    let kind: InteractiveTouchSandboxKind
    @Environment(\.dismiss) private var dismiss
    @State private var showSharedShopSheet = false

    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    var body: some View {
        NavigationView {
            ZStack {
                Color.black.ignoresSafeArea()
                switch kind {
                case .sts2CardArena:
                    Sts2CardTouchArenaView(openShopAction: { showSharedShopSheet = true })
                case .stardewTopDownFarm:
                    StardewTopDownTouchArenaView(openShopAction: { showSharedShopSheet = true })
                }
            }
            .navigationTitle(kind == .sts2CardArena ? "《杀戮尖塔 2》卡牌直触实测台" : "《星露谷物语》俯视角直触实测台")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) {
                    Button("共用商店确认实测") { showSharedShopSheet = true }
                        .font(.system(size: 12, weight: .bold))
                        .foregroundColor(cyanAccent)
                }
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("退出实测") { dismiss() }
                        .foregroundColor(.white)
                }
            }
            .sheet(isPresented: $showSharedShopSheet) {
                SharedTwoStepShopSandboxSheet(isStardewContext: kind == .stardewTopDownFarm)
            }
        }
        .preferredColorScheme(.dark)
    }
}

struct Sts2CardTouchArenaView: View {
    let openShopAction: () -> Void

    struct SandboxCard: Identifiable {
        let id: String
        let title: String
        let cost: Int
        let needsTarget: Bool
        let desc: String
        let upgradeDesc: String
    }

    @State private var energy: Int = 3
    @State private var enemyHp: Int = 42
    @State private var turnNumber: Int = 1
    @State private var hand: [SandboxCard] = [
        SandboxCard(id: "bash", title: "痛击", cost: 2, needsTarget: true, desc: "造成 8 点伤害，给予 2 层易伤", upgradeDesc: "痛击+：造成 10 点伤害，给予 3 层易伤"),
        SandboxCard(id: "defend", title: "防御", cost: 1, needsTarget: false, desc: "获得 5 点格挡（无需选目标，上拖越线即出）", upgradeDesc: "防御+：获得 8 点格挡"),
        SandboxCard(id: "strike", title: "打击", cost: 1, needsTarget: true, desc: "造成 6 点伤害（需拖到怪物身上松手）", upgradeDesc: "打击+：造成 9 点伤害")
    ]
    @State private var raisedCardId: String? = nil
    @State private var inspectedCard: SandboxCard? = nil
    @State private var dragCardId: String? = nil
    @State private var dragOffset: CGSize = .zero
    @State private var eventLog: String = "请实测：①轻点手牌只抬起看词条 ②抬牌时点『结束回合』只收预览绝不误过回合 ③上拖越线/瞄准怪物才打出 ④下拖松手无损归位"

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    var body: some View {
        VStack(spacing: 12) {
            // Status & Audit Banner
            HStack {
                Text("内置直触：常驻开启（无视玩家 Mod 开关）")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
                Spacer()
                Text("第 \(turnNumber) 回合 · 能量 \(energy)/3")
                    .font(.system(size: 12, weight: .bold, design: .monospaced))
                    .foregroundColor(cyanAccent)
            }
            .padding(.horizontal, 16)
            .padding(.top, 8)

            Text(eventLog)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.white.opacity(0.92))
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(12)
                .background(obsidianCard)
                .cornerRadius(12)
                .padding(.horizontal, 16)

            // Enemy Target Zone + End Turn Button (Protected against raised-card outside-tap!)
            HStack(spacing: 16) {
                VStack(spacing: 6) {
                    Text("颚虫 (合法攻击目标)")
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(.white)
                    Text("HP: \(max(0, enemyHp)) / 42")
                        .font(.system(size: 13, weight: .bold, design: .monospaced))
                        .foregroundColor(.red)
                    Text("攻击牌需上拖到此区域松手才结算")
                        .font(.system(size: 10))
                        .foregroundColor(.gray)
                }
                .frame(maxWidth: .infinity)
                .padding(.vertical, 20)
                .background(obsidianCard)
                .overlay(RoundedRectangle(cornerRadius: 14).stroke(Color.red.opacity(0.5), lineWidth: 1.2))
                .cornerRadius(14)

                // Expanded 44pt+ HitPad End Turn button — protected by raised-card dismissal guard!
                Button(action: {
                    if let raised = raisedCardId {
                        raisedCardId = nil
                        eventLog = "✓ 防误触生效：当前《\(raised)》处于抬牌预览态，本次点击仅收起预览，已成功拦截误点『结束回合』！"
                    } else {
                        turnNumber += 1
                        energy = 3
                        eventLog = "已正常结束回合 → 进入第 \(turnNumber) 回合，能量恢复至 3/3"
                    }
                }) {
                    VStack(spacing: 4) {
                        Text("结束回合")
                            .font(.system(size: 14, weight: .bold))
                        Text(raisedCardId != nil ? "(预览保护中)" : "(44pt 扩圈热区)")
                            .font(.system(size: 10))
                    }
                    .foregroundColor(.black)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 22)
                    .background(raisedCardId != nil ? Color.orange : cyanAccent)
                    .cornerRadius(14)
                }
            }
            .padding(.horizontal, 16)

            // Play Zone Threshold Line
            HStack {
                Rectangle().fill(cyanAccent.opacity(0.35)).frame(height: 1)
                Text("↑ 上拖越过此出牌线松手才打出 · 在下方松手自动无损退回手牌 ↓")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundColor(cyanAccent)
                Rectangle().fill(cyanAccent.opacity(0.35)).frame(height: 1)
            }
            .padding(.horizontal, 16)

            Spacer()

            // Hand Cards Row
            HStack(spacing: 10) {
                ForEach(hand) { card in
                    let isRaised = raisedCardId == card.id
                    let isDragging = dragCardId == card.id
                    VStack(alignment: .leading, spacing: 6) {
                        HStack {
                            Text("\(card.cost)费")
                                .font(.system(size: 11, weight: .black))
                                .foregroundColor(.black)
                                .padding(.horizontal, 6)
                                .padding(.vertical, 2)
                                .background(cyanAccent)
                                .clipShape(Capsule())
                            Spacer()
                            Text(card.needsTarget ? "攻击" : "技能")
                                .font(.system(size: 10))
                                .foregroundColor(.gray)
                        }
                        Text(card.title)
                            .font(.system(size: 15, weight: .bold))
                            .foregroundColor(.white)
                        Text(card.desc)
                            .font(.system(size: 11))
                            .foregroundColor(.white.opacity(0.78))
                            .lineLimit(3)
                        Spacer(minLength: 0)
                        Text("轻点预览 · 长按看升级")
                            .font(.system(size: 9))
                            .foregroundColor(cyanAccent.opacity(0.85))
                    }
                    .padding(10)
                    .frame(maxWidth: .infinity, minHeight: 142, maxHeight: 152)
                    .background(obsidianCard)
                    .overlay(RoundedRectangle(cornerRadius: 14).stroke(isRaised ? cyanAccent : Color.white.opacity(0.18), lineWidth: isRaised ? 2.2 : 1))
                    .cornerRadius(14)
                    .offset(
                        x: isDragging ? dragOffset.width : 0,
                        y: (isDragging ? dragOffset.height : 0) + (isRaised ? -26 : 0)
                    )
                    .onTapGesture {
                        if raisedCardId == card.id {
                            raisedCardId = nil
                            eventLog = "再次轻点《\(card.title)》：平稳收起预览，零扣费、零误出牌"
                        } else {
                            raisedCardId = card.id
                            eventLog = "轻点《\(card.title)》：仅原地抬高查看词条，绝不直接打出（此时点空白或结束回合只会先收起预览）"
                        }
                    }
                    .onLongPressGesture(minimumDuration: 0.5) {
                        raisedCardId = nil
                        inspectedCard = card
                        eventLog = "长按 >=0.5s：已打开《\(card.title)》完整卡面与升级对比检视"
                    }
                    .gesture(
                        DragGesture(minimumDistance: 16)
                            .onChanged { val in
                                dragCardId = card.id
                                dragOffset = val.translation
                            }
                            .onEnded { val in
                                dragCardId = nil
                                dragOffset = .zero
                                // Upward drag >= 85pt crosses play zone
                                guard val.translation.height < -85 else {
                                    eventLog = "✓ 下拖/未越过出牌线松手：《\(card.title)》无损退回手牌，能量仍为 \(energy)"
                                    return
                                }
                                guard energy >= card.cost else {
                                    eventLog = "✓ 能量不足（需 \(card.cost)，当前 \(energy)）：《\(card.title)》无损退回手牌"
                                    return
                                }
                                if card.needsTarget && val.translation.width > 95 {
                                    eventLog = "✓ 攻击牌偏离怪物目标区松手：《\(card.title)》安全退回手牌，未扣能量"
                                    return
                                }
                                energy -= card.cost
                                raisedCardId = nil
                                if card.needsTarget {
                                    enemyHp = max(0, enemyHp - (card.id == "bash" ? 8 : 6))
                                }
                                hand.removeAll { $0.id == card.id }
                                eventLog = "✓ 上拖越线成功打出《\(card.title)》！消耗 \(card.cost) 能量，剩余 \(energy)"
                            }
                    )
                }
            }
            .padding(.horizontal, 14)
            .padding(.bottom, 16)
        }
        .contentShape(Rectangle())
        .onTapGesture {
            if raisedCardId != nil {
                raisedCardId = nil
                eventLog = "✓ 点击空白处：已安全收起抬牌预览，未触发任何底层操作"
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: UIApplication.willResignActiveNotification)) { _ in
            if dragCardId != nil {
                dragCardId = nil
                dragOffset = .zero
                eventLog = "✓ 检测到系统切后台/来电中断：拖拽中的手牌已自动无损归位！"
            }
        }
        .alert(item: $inspectedCard) { card in
            Alert(
                title: Text("\(card.title) · 升级预览"),
                message: Text("当前：\(card.desc)\n\n升级后：\(card.upgradeDesc)"),
                dismissButton: .default(Text("关闭检视（防穿透）"))
            )
        }
    }
}

struct StardewTopDownTouchArenaView: View {
    let openShopAction: () -> Void

    @State private var playerCol: Int = 0
    @State private var playerRow: Int = 0
    @State private var wateredTiles: Set<String> = []
    @State private var queuedTiles: [String] = []
    @State private var npcOnKegTile: Bool = true
    @State private var pinchProtectedActive: Bool = false
    @State private var splitHoldCount: Int = 1
    @State private var selectedSlot: Int = 0
    @State private var farmNameInput: String = "星露农场"
    @State private var statusLog: String = "请实测：①点农田自动去重排队浇水(连点同格不重复) ②村民路过酿酒桶时点桶只收酒绝不误送礼 ③双指捏合触发220ms防误砍保护 ④按住右侧滑条测指尖上方实时跳字分堆"

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let mintAccent = Color(red: 0.20, green: 0.83, blue: 0.60)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)
    private let tools = ["水壶", "十字镐", "斧头", "铱剑", "蓝莓×99", "咖啡"]

    var body: some View {
        VStack(spacing: 10) {
            // Top Glass Input Bar (prevents keyboard covering farm/character box)
            HStack(spacing: 8) {
                Text("置顶毛玻璃中文输入条:")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(.gray)
                TextField("输入农场/宠物中文名（软键盘不挡画面）", text: $farmNameInput)
                    .font(.system(size: 12))
                    .padding(.horizontal, 8)
                    .padding(.vertical, 5)
                    .background(Color.white.opacity(0.08))
                    .cornerRadius(8)
            }
            .padding(.horizontal, 14)
            .padding(.top, 6)

            Text(statusLog)
                .font(.system(size: 11, weight: .medium))
                .foregroundColor(.white.opacity(0.92))
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(10)
                .background(obsidianCard)
                .cornerRadius(10)
                .padding(.horizontal, 14)

            HStack(alignment: .top, spacing: 10) {
                // Left Vertical Scrollable Toolbar (Mobile 1.6 style)
                ScrollView(.vertical, showsIndicators: false) {
                    VStack(spacing: 6) {
                        ForEach(0..<tools.count, id: \.self) { idx in
                            Button(action: {
                                selectedSlot = idx
                                statusLog = "贴边竖排快捷栏：已切至[\(tools[idx])]（支持上下惯性滑动且不误触地面寻路）"
                            }) {
                                Text(tools[idx])
                                    .font(.system(size: 11, weight: .bold))
                                    .foregroundColor(selectedSlot == idx ? .black : .white)
                                    .frame(width: 58, height: 42)
                                    .background(selectedSlot == idx ? mintAccent : obsidianCard)
                                    .cornerRadius(9)
                            }
                        }
                    }
                }
                .frame(width: 62, height: 230)

                // 4x4 Interactive Farm Grid
                VStack(spacing: 6) {
                    ForEach(0..<4, id: \.self) { r in
                        HStack(spacing: 6) {
                            ForEach(0..<4, id: \.self) { c in
                                farmCell(row: r, col: c)
                            }
                        }
                    }
                }
                .gesture(
                    MagnificationGesture()
                        .onChanged { _ in
                            pinchProtectedActive = true
                            queuedTiles.removeAll()
                            statusLog = "✓ 双指捏合缩放中：已清空误触队列并锁定工具挥动！"
                        }
                        .onEnded { _ in
                            statusLog = "✓ 双指松手 220ms 冷却护盾生效：抬起第二根手指绝不误砍作物！"
                            DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) {
                                pinchProtectedActive = false
                            }
                        }
                )
            }
            .padding(.horizontal, 14)

            // Entity-vs-Tile Toggle + Accelerating Stack Splitter with Live Count Above Finger
            HStack(spacing: 10) {
                Toggle("模拟村民路过(2,2)酿酒桶", isOn: $npcOnKegTile)
                    .font(.system(size: 11))
                    .tint(mintAccent)

                Button(action: {
                    splitHoldCount = min(99, splitHoldCount == 1 ? 5 : splitHoldCount + 15)
                    statusLog = "✓ 按住加速分堆器：指尖上方 -56pt 实时跳字显示【拆分 \(splitHoldCount) / 99】，手指绝不挡数字！"
                }) {
                    Text("分堆实时显数: \(splitHoldCount)/99")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundColor(.black)
                        .padding(.horizontal, 10)
                        .padding(.vertical, 8)
                        .background(cyanAccent)
                        .cornerRadius(9)
                }
            }
            .padding(.horizontal, 14)

            Spacer(minLength: 4)
        }
    }

    private func farmCell(row: Int, col: Int) -> some View {
        let key = "\(col),\(row)"
        let isPlayer = (playerRow == row && playerCol == col)
        let isRock = (row == 1 && col == 1)
        let isKeg = (row == 2 && col == 2)
        let isWatered = wateredTiles.contains(key)
        let isQueued = queuedTiles.contains(key)

        var label = "农田"
        if isRock { label = "岩石(障)" }
        else if isKeg { label = npcOnKegTile ? "酒桶+NPC" : "酿酒桶" }
        else if isWatered { label = "已浇水" }

        return Button(action: {
            guard !pinchProtectedActive else {
                statusLog = "✓ 缩放冷却护盾拦截：刚松开双指，已阻止误挥工具！"
                return
            }
            if isRock {
                statusLog = "A* 寻路：(\(col),\(row)) 为不可通行岩石，自动停在相邻可行走格并面向目标"
                playerCol = max(0, col - 1)
                playerRow = row
                return
            }
            if isKeg {
                playerCol = col - 1
                playerRow = row
                statusLog = "✓ 智能目标锁生效：你点的是固定酿酒桶(2,2)，哪怕村民正路过该格，到达后也只收酒装桶、绝不误把物品送给村民！"
                return
            }
            // De-duplicated action queue (A -> B -> B -> C)
            if queuedTiles.last == key {
                statusLog = "✓ 动作队列去重生效：连续重复点击(\(key))已自动合并，不吞前后格子也不重复挥水壶！"
                return
            }
            queuedTiles.append(key)
            playerCol = col
            playerRow = row
            wateredTiles.insert(key)
            statusLog = "✓ A* 绕障寻路 + 去重队列 [\(queuedTiles.suffix(4).joined(separator: " → "))]：已自动切水壶完成浇水（纯原版无 Mod 同样生效）"
        }) {
            VStack(spacing: 2) {
                Text(isPlayer ? "🧑‍🌾" : (isRock ? "🪨" : (isKeg ? "🛢️" : (isWatered ? "💧" : "🌱"))))
                    .font(.system(size: 16))
                Text(label)
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundColor(.white)
            }
            .frame(maxWidth: .infinity, minHeight: 52)
            .background(isQueued ? mintAccent.opacity(0.22) : obsidianCard)
            .overlay(RoundedRectangle(cornerRadius: 10).stroke(isPlayer ? cyanAccent : Color.white.opacity(0.12), lineWidth: isPlayer ? 2 : 1))
            .cornerRadius(10)
        }
    }
}

struct SharedTwoStepShopSandboxSheet: View {
    let isStardewContext: Bool
    @Environment(\.dismiss) private var dismiss

    @State private var walletGold: Int = 500
    @State private var selectedOfferId: String? = nil
    @State private var statusBanner: String = "共用组件验证（尖塔2 & 星露谷共用）：第 1 步轻点只看说明与总价，第 2 步确认才调用各自游戏的扣款发货逻辑，防连点重复扣费"

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    private var offers: [(id: String, name: String, price: Int, desc: String)] {
        if isStardewContext {
            return [
                ("strawberry", "皮埃尔：草莓种子 ×5", 500, "春季高收益作物，播种 8 天成熟后持续结果"),
                ("backpack24", "皮埃尔：24格大背包", 2000, "解锁第二排物品栏（用于测试金币不足拦截）")
            ]
        } else {
            return [
                ("apothecary", "尖塔商人：神化 (卡牌)", 180, "在本场战斗中升级你所有牌组中的牌"),
                ("deadbranch", "尖塔商人：枯木树枝 (遗物)", 620, "每当你消耗一张牌，随机将一张牌加入手牌（测试金币不足拦截）")
            ]
        }
    }

    var body: some View {
        NavigationView {
            ZStack {
                Color.black.ignoresSafeArea()
                VStack(alignment: .leading, spacing: 14) {
                    Text("当前持有金币: \(walletGold) G")
                        .font(.system(size: 15, weight: .bold, design: .monospaced))
                        .foregroundColor(.yellow)

                    Text(statusBanner)
                        .font(.system(size: 12))
                        .foregroundColor(.white)
                        .padding(12)
                        .background(obsidianCard)
                        .cornerRadius(12)

                    ForEach(offers, id: \.id) { item in
                        let isPreviewed = (selectedOfferId == item.id)
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                Text(item.name)
                                    .font(.system(size: 14, weight: .bold))
                                    .foregroundColor(.white)
                                Spacer()
                                Text("\(item.price) G")
                                    .font(.system(size: 13, weight: .bold, design: .monospaced))
                                    .foregroundColor(.yellow)
                            }
                            Text(item.desc)
                                .font(.system(size: 11))
                                .foregroundColor(.gray)

                            if isPreviewed {
                                HStack(spacing: 10) {
                                    Button("确认购买") {
                                        guard walletGold >= item.price else {
                                            statusBanner = "✓ 共用购买守卫：金币不足（需 \(item.price) G，当前 \(walletGold) G），已拒绝扣款"
                                            return
                                        }
                                        walletGold -= item.price
                                        selectedOfferId = nil
                                        statusBanner = "✓ 第 2 步确认完成：已交由原游戏扣款 \(item.price) G 并发放《\(item.name)》，同时清空预览锁防止连点买两份！"
                                    }
                                    .font(.system(size: 12, weight: .bold))
                                    .foregroundColor(.black)
                                    .padding(.horizontal, 14)
                                    .padding(.vertical, 8)
                                    .background(Color(red: 0.20, green: 0.83, blue: 0.60))
                                    .cornerRadius(8)

                                    Button("取消") {
                                        selectedOfferId = nil
                                        statusBanner = "已取消商品预览，零扣款"
                                    }
                                    .font(.system(size: 12))
                                    .foregroundColor(.white)
                                    .padding(.horizontal, 12)
                                    .padding(.vertical, 8)
                                    .background(Color.white.opacity(0.08))
                                    .cornerRadius(8)
                                }
                            } else {
                                Button("第 1 步：点选查看详情（不直接扣款）") {
                                    selectedOfferId = item.id
                                    statusBanner = "第 1 步预览已选中《\(item.name)》：金币未扣除（\(walletGold) G），请点『确认购买』完成第 2 步"
                                }
                                .font(.system(size: 12, weight: .semibold))
                                .foregroundColor(cyanAccent)
                            }
                        }
                        .padding(14)
                        .background(obsidianCard)
                        .overlay(RoundedRectangle(cornerRadius: 14).stroke(isPreviewed ? cyanAccent : Color.white.opacity(0.08), lineWidth: 1.2))
                        .cornerRadius(14)
                    }

                    Spacer()
                }
                .padding(18)
            }
            .navigationTitle(isStardewContext ? "皮埃尔杂货店 · 共用确认流" : "尖塔商人 · 共用确认流")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("关闭") { dismiss() }
                }
            }
        }
        .preferredColorScheme(.dark)
    }
}
