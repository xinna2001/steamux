# SteaMux

**极简 Steam 正版独立游戏掌机启动器与隔离模组平台（Apple iOS/iPadOS + Android 双端）**

[![License: MIT](https://img.shields.io/badge/License-MIT-38BDF8.svg)](LICENSE)
[![Zero Game Assets](https://img.shields.io/badge/Copyright%20Assets-0%25%20Bundled-34D399.svg)](THIRD_PARTY_NOTICES.md)

SteaMux（`com.xinna.steamux`）采用与 **ARMux** 一脉相承的 **Spatial Obsidian（深空黑曜玻璃）** 极简视觉体系，专为希望在手机与平板上**直接拉取自己 Steam 账号内正版独立游戏、保留电脑端 100% 完整原版功能与操作、双向同步 Steam 云存档、累计游玩时长并一键管理创意工坊 / N 网模组**的玩家打造。

> **合规与纯净原则**：本仓库与安装包**不包含任何商业游戏本体、美术贴图、音频或版权二进制**（每次构建均经自动化扫描拦截验证）。玩家须登录本人拥有对应正版授权的 Steam 账号拉取游戏；若账号尚未拥有某款支持的游戏，界面将清晰引导前往 Steam 商店购买正版并支持买后一键刷新入库状态。

---

## 核心特性

1. **极简游戏优先界面（< 40ms 原生冷启动）**
   - 底部仅设 **「游戏库」** 与 **「账号与设置」** 两个页签。
   - 游戏库顶部筛选默认聚焦 **「已安装」**（第一顺位），其次为 **「可下载游戏」**（第二顺位），无冗余全局搜索框干扰。
2. **统一核心框架 + 按游戏微定制适配器（`IGameAdapter`）**
   - **《杀戮尖塔 2》（`AppID 2868840`）**：`iOS + Android 双端原生` · Godot 4.5.1 + Mono 0%-JIT 解释器 · Steam 创意工坊 · **100% 纯净原版默认（零强塞内置作弊开关）**。
   - **《星露谷物语》（`AppID 413150`）**：`iOS + Android 双端原生` · FNA + **SMAPI 4.5.2 无损双模引导**（随时一键切换模组模式与只读纯净原版）· N 网（Nexus Mods）`nxm://` 接管。
   - **《卡牌生存：奇幻森林》（`AppID 2868860`）**：`iOS + Android 双端原生` · Unity 2019.4 + HybridCLR 零 JIT 解释器 + Mac Metal / Vulkan 资产头无损重定向 + BepInEx 5.4 · N 网生态。
   - **《饥荒联机版》（`AppID 322330`）**：`Android 专享满血版` · 100% 完整电脑版原包无删减直跑（Box64 + Wine + DXVK 独立子进程）· 支持 Steam 创意工坊 Lua 模组与电脑端好友跨端联机。
3. **进程级与按需引擎隔离（告别臃肿与打架）**
   - 启动器壳包体轻量（< 5 MB），各游戏运行时引擎包按需独立拉取。
   - Android 端采用操作系统级独立子进程（`:engine_sts2` / `:engine_sdv` / `:engine_csff` / `:engine_dst` + `:steam_sync` 云同步守护），退出即彻底回收内存；iOS 端采用按游戏物理隔离的 `Documents/games/<appId>/home` 沙盒。
4. **单游戏作用域无损一键更新 & 进阶模组治理**
   - 更新严格收敛在单款游戏详情页内（可独立勾选更新游戏本体或本游戏已装 Mod），绝不误动其他游戏。
   - 自动区分 **「前置核心库」**（置顶优先加载）与 **「玩法与内容模组」**、支持 **本地中文备注（不改磁盘文件夹名，更新不丢失）**、缺失前置黄框预警与一键补齐、拓扑排序及 10 槽存档快照保险箱。
5. **本机持久加密登录 & 2.5s 国内容灾诊断**
   - Steam 密码优先登录（免第二台设备扫码）+ N 网内置持久 Cookie 浏览器，令牌经 **iOS Keychain / Android Keystore** 硬件级 `AES-256-GCM` 持久保存。
   - 内置 2.5 秒三色线路诊断，创意工坊超时自动切换国内加速路线，断网亦可 100% 离线启动本机已装游戏。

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
# 运行跨语言全量测试（.NET 8 核心与四款适配器 + C11 引擎桥 + 零侵权资产扫描）
python3 -m unittest discover -s tests -v
```

## 开源协议
本项目基于 [MIT License](LICENSE) 开源，第三方致谢详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
