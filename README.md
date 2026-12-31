# SteaMux

**极简 Steam 正版独立游戏掌机启动器与隔离模组平台（Apple iOS/iPadOS + Android 双端）**

[![License: MIT](https://img.shields.io/badge/License-MIT-38BDF8.svg)](LICENSE)
[![Zero Game Assets](https://img.shields.io/badge/Copyright%20Assets-0%25%20Bundled-34D399.svg)](THIRD_PARTY_NOTICES.md)

SteaMux（`com.xinna.steamux`）采用与 **ARMux** 一脉相承的 **Spatial Obsidian（极简黑曜玻璃）** 19 屏视觉体系与孪生钛金液态玻璃 **S** 图标，专为在手机与平板上拉取本人 Steam 账号正版独立游戏、管理多 DLC 合包、隔离原版与模组存档、以及一键治理创意工坊 / N 网模组的玩家打造。

> **合规与纯净原则**：本仓库与安装包**不包含任何商业游戏本体、美术贴图、音频或版权二进制**（每次构建均经自动化扫描拦截验证）。玩家须登录本人拥有对应正版授权的 Steam 账号拉取游戏，或手动导入本人合法拥有的正版文件。

---

## 核心特性

1. **19 屏极简黑曜玻璃界面（120Hz ProMotion 顺滑 · 零误触大厅震动）**
   - 底部仅设 **「游戏大厅」** 与 **「导入与设置」** 两个页签；游戏大厅支持 **「海报墙 / 列表」** 一键切换。
   - iOS 端内置 CoreText 原生苹方中文字体直连与开源中文字体兜底，彻底告别方块乱码；大厅全程零误触马达震动。
2. **双端游戏阵容与诚实运行边界（`IGameAdapter` + 多 DLC 自动合并）**
   - **《杀戮尖塔 2》（`AppID 2868840`）**：`iOS 内嵌 Godot 4.5.1 + Mono 原生 0%-JIT 直玩（支持 Steam 云存档手动双向同步）` + `Android 独立引擎运行器引导与本机双轨隔离存档` · 支持 Steam 创意工坊模组与 10 槽快照保险箱（原版 / 模组双轨物理隔离，互不覆盖）。
   - **《星露谷物语》（`AppID 413150`）**：`Android 独立进程与 SMAPI 4.5.2 双模引导` · `iOS 支持正版下载、本机 10 槽存档备份与文件导出`（下载前明确标注当前设备运行边界）。
   - **《土豆兄弟》（`AppID 1942280`）**：`iOS 支持 Steam PICS 多 DLC 自动检测合包下载与本机导出` · `Android 支持正版 .pck 与多 DLC（如《深海魔怪》《新黎明》）自动合包校验引导与 steamux-merged-dlcs.json 清单生成`。
   - **《卡牌生存：奇幻森林》（`AppID 2868860`）**：`Android 专享` · Unity + BepInEx 5.4 模组目录与本机存档保险箱（受未越狱 iOS 零 JIT 限制，不在 iOS 端虚假展示）。
   - **《饥荒联机版》（`AppID 322330`）**：`Android 专享` · 独立子进程引导与模组 / 存档隔离管理。
3. **包体无损瘦身与进程 / 账号级存档隔离**
   - **iOS 无损瘦身底座**：通过裁剪未引用 BCL 程序集并对非热路径基础库启用 Mono 解释执行，IPA 包体由 `122.6 MB` 无损缩减至 `~96.3 MB`（原生框架体积缩减约 `30%`），零删减游戏逻辑且无需运行时二次下载底座。
   - **防丢档原子事务**：10 槽备份恢复遵循「先固定并校验源快照 → 免裁剪创建恢复前自动备份 → 原子替换 → 成功后裁剪旧槽」铁律；按 Steam 账号与游戏物理隔离存档目录，一键更新前强制备份校验（备份失败立即中止更新）。
4. **ARMux 同款双源 Ed25519 应用内自更新**
   - 同时接入 **CNB 国内极速镜像** 与 **GitHub Releases** 双源，内置固定公钥 `Ed25519` 清单签名校验：iOS 端一键唤起 `SideStore` 更新，Android 端校验固定签名证书与 `SHA-256` 后直装覆盖升级。

---

## 安装与一键更新

### iPhone / iPad（SideStore / AltStore 免越狱安装）
- **SideStore / AltStore 订阅源（国内 CNB 极速镜像）**：
  `https://cnb.cool/xinna2001/steamux/-/releases/latest/download/altstore-source-cnb.json`
- **SideStore / AltStore 订阅源（GitHub 官方源）**：
  `https://github.com/xinna2001/steamux/releases/latest/download/altstore-source.json`

### Android（固定签名证书 · 支持无缝覆盖升级）
- 前往 [CNB 国内极速镜像 Releases](https://cnb.cool/xinna2001/steamux/-/releases) 或 [GitHub Releases](https://github.com/xinna2001/steamux/releases) 下载最新 `SteaMux-<版本>-android-arm64.apk` 直接安装。

---

## 本地开发与验证

```bash
# 运行跨语言全量测试（.NET 8 核心与适配器 + JDK 21 Android 存档与多 DLC 回归 + C11 桥接 + 零侵权资产扫描）
python3 -m unittest discover -s tests -v
```

## 开源协议
本项目基于 [MIT License](LICENSE) 开源，第三方致谢详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
