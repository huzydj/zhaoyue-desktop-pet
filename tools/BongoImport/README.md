# Bongo Cat 皮肤导入

在「陪伴形态」菜单点击「选择 Bongo Cat 皮肤文件夹…」，再开启「键鼠节奏与手柄联动」。输入仅在本机驱动画面，移动皮肤目录后需重新选取。以下格式均使用你自己制作或获准使用的素材。

## 直接加载 PNG

| 可选的目录 | 支持的内容 |
| --- | --- |
| [bongocat-osu 的 mania 目录](https://github.com/kuroni/bongocat-osu/blob/master/src/mania.cpp#L30-L53) | 选 `img/mania`、`4K` 或 `7K`。同时有两套时优先 4K。左右手从 `mania` 读取，背景和可选键光从对应布局读取。 |
| [Moon 的单个皮肤目录](https://github.com/shamate-tv/desk_pet_for_Moon_/blob/main/README.md) | 选含 `skin.json`、`bg.png`、`paw_l.png` 和 `paw_r.png` 的文件夹。可加 `eyes_closed.png`。支持 `lift`、`paw_boxes` 和 `eye_box`。 |

所有图层用相同画布，底部对齐，按比例缩放。单张 PNG 每边最多 4096 像素，文件不超过 32 MiB。左右手按节奏交替，不读取键名表、脚本、快捷键或真实按键内容。mania 只取每侧一个代表动作，4K 使用 `left2`、`right0` 和可选键光 `1`、`2`，7K 使用 `left1`、`right1` 和可选键光 `1`、`5`。两种都需要 `leftup.png`、`rightup.png` 和对应的 `bg.png`。Moon 的手部直接在原画位置上抬落下，忽略皮肤的光标追踪和逐键定位配置。

## 可选的 Live2D 离线转换

适用于使用 [ayangweb/BongoCat 的手部参数](https://github.com/ayangweb/BongoCat/blob/master/crates/bongocat-live2d/src/parameter.rs)的自备模型。模型需要有完整可见的默认姿势，左右手各有从 0 抬起到 1 按下的独立参数。运行工具需要 Node.js、Playwright、Chrome 和可用于你模型的 Cubism Core。桌宠运行时无需这些依赖。

在当前完整开发工作区内，可以从 `DesktopPet` 目录执行以下命令。第二个参数须为尚不存在的新目录。

```powershell
node tools/BongoImport/import.cjs "D:\MyPet\keyboard\pet.model3.json" "D:\MyPet\desk-poses"
```

默认参数名为 `CatParamLeftHandDown` 和 `CatParamRightHandDown`。若模型作者使用不同名称，在最后按左、右顺序指定。

```powershell
node tools/BongoImport/import.cjs "D:\MyPet\keyboard" "D:\MyPet\alternate" LeftTap RightTap
```

在独立仓库运行前，可用以下环境变量指定**可信本地依赖**。不要把待导入的皮肤目录当作依赖目录。

| 变量 | 指向 |
| --- | --- |
| `PLAYWRIGHT_MODULE` | Playwright 包，例如 `D:\tools\node_modules\playwright` |
| `BONGO_CHROME` | 本地 Chrome 可执行文件 |
| `BONGO_VENDOR` | 含 `live2dcubismcore.min.js`、`pixi-6.5.10.min.js`、`pixi-live2d-display-0.4.0.min.js` 的可信文件夹。自行准备适用的运行库，不随工具分发。 |

单个模型模式只读取选中模型目录中的 `.model3.json`、`.moc3` 和 PNG 纹理，用内存资源表离线渲染。导出 640×480 的四种手势。如果模型还支持 `ParamEyeLOpen` 和 `ParamEyeROpen`，一并生成四种闭眼手势。把输出文件夹选为 Bongo Cat 皮肤即可。

## Mver 多形态模型

如果模型用外置 PNG 替换落下的手，单转 `cat_model` 会丢手。请选同时含 `config.json` 和 `img` 的根目录，依赖与上面的离线转换相同。无需启动原程序。

```powershell
node tools/BongoImport/import.cjs "D:\MyPet\Mver" "D:\MyPet\Converted"
```

转换器查找 `img/<模式>/cat_model`，每种找到的模式单独生成 480×480 图层包。用桌宠的文件夹选择器选择输出里的一个子目录。

| 输出子目录 | 输入与外置素材 |
| --- | --- |
| `standard` | 她的左手按 `hand` 键位表落下，右手随鼠标移动，区分左右键 |
| `keyboard` | 按 `lefthand`、`righthand` 分别选择键盘动作，允许双手同时按键 |
| `gamepad` | 仅响应 XInput 的双摇杆、摇杆按下、十字键、ABXY、肩键和扳机 |

现支持方形模型和同一画布的方形手部 PNG，配置每行绑定一个键，按行号读取 `0.png` 等图层。鼠标和摇杆各有 5×5 个位置。每只手同时只显示一个落点，键位覆盖取决于作者提供的图层。单张模型纹理边长最多 16384 像素，所有纹理合计最多 8192×16384 像素。

只取按钮编号与对应的固定文件名，不运行皮肤程序、外部动作、物理效果或插件，不加载按键音、文字气泡或快捷命令。桌宠运行时直接使用转换好的 PNG 和 `skin.json`，无需原程序和浏览器。其他模型的特殊参数或动态表情可能不适用。

## 验证

- `node tools/BongoImport/check.cjs` 使用合成头部数据检查资源边界和路径限制。
- 构建 `Tests/Zhaoyue.Checks.csproj` 后运行 `Zhaoyue.Checks.exe --bongo`，用透明几何图层验证两种 PNG 布局、4K 和 7K 切换、眨眼、姿势选择、尺寸校验和像素命中。
