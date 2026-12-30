# 导入 VPet 图片

在托盘的「陪伴形态 → 选择 VPet 动作文件夹…」里选已解压的模组、`pet` 或单个模型目录。多个角色共用一个包时，请直接选中其中一个角色。支持单张 PNG，也可选只含一组逐帧 PNG 的文件夹。

Steam 用户可以直接选择安装目录中的素材，无需复制。保留所选目录，移动或取消订阅后需要重新选择。

| 来源 | 从 Steam 库的 `steamapps` 目录进入 |
| --- | --- |
| 本体 · 萝莉斯 | `common\VPet\mod\0000_core\pet\vup` |
| PCat DLC · Pancake | `common\VPet\mod\1001_DLC_PCat\pet\pcat` |
| 创意工坊角色 | `workshop\content\1920960\<订阅编号>\pet\<角色目录>` |

本体和 PCat 的待机、说话、提起、睡觉、庆祝已用实际图集验证。创意工坊中的 Sleep 和 BetterTalk2 是功能插件，不提供角色动作。仅有模组描述和图标的插件目录会提示改选角色模组。

- 按数字顺序播放同一目录下的 PNG。文件名如 `frame_002_80.png`，最后的 `80` 是这一帧的毫秒数。缺少时长时，序列默认每帧 80 毫秒，单图默认 1000 毫秒。时长范围为 10 到 60000 毫秒。
- 识别 `Default/Nomal/1`、`Say/Self/A`、`Say/Self/B_1`、`Say/Self/C`、`Raise/Raised_Static`、`Touch_Head`、`Think`、`Sleep`、`IDEL/yawning` 等常用目录。平时优先 Nomal，也接受 Normal。摸头和开心动作优先 Happy。同类多套变体取排序靠前的一套。
- 支持 A、B、C 和 A_Start、B_Loop、C_End。持续状态进入后循环 B，回待机时播放 C。松手用拎起动作的 C。一次性动作完整播放一轮。新动作可以打断上一段。语音触发 Say，口型取决于画师提供的画面。
- 可读角色描述 `pet#demo:|path#demo:|`，以及 `info.lps` 中的 `picture` 和 `pnganimation`，例如 `picture#rest:|graph#Default:|mode#Nomal:|animat#Single:|path#rest.png:|length#800:|`。动作循环由桌宠状态控制。缺少专用动作会尝试相近动作或待机。
- 只读取图片及上述描述字段。不会执行脚本、载入插件或联网取素材。路径限所选目录内，指向外部的相对路径、绝对路径和目录链接不支持。请使用来源可信且有权使用的素材。
- 不含 VPet 的养成、物品叠图、程序动画、APNG 动画解码、完整 LPS 语法和随机变体调度。没有附带第三方美术素材。

单张 PNG 上限 16 MiB、宽高各 4096 像素，单段上限 2048 帧。播放时等比缩至最多 360×480 像素，保留待机首帧，按需预读下一帧。缓存最多 96 帧，按每像素 4 字节估算上限 24 MiB。这个数不含待机首帧、解码中的原图、WPF 和进程其他占用。

目录和时间规则参考上游 [GraphInfo](https://github.com/LorisYounger/VPet/blob/main/VPet-Simulator.Core/Graph/GraphInfo.cs)、[PetLoader](https://github.com/LorisYounger/VPet/blob/main/VPet-Simulator.Core/Handle/PetLoader.cs)、[PNGAnimation](https://github.com/LorisYounger/VPet/blob/main/VPet-Simulator.Core/Graph/PNGAnimation.cs) 和 [Picture](https://github.com/LorisYounger/VPet/blob/main/VPet-Simulator.Core/Graph/Picture.cs)。
