# QuickLocalization使用详解

+ 本文档为正义之怒MOD外挂汉化工具Quick Localization的使用说明
+ 文档前半部分为使用方式，普通玩家只需要阅读此部分
+ 文档后半部分为运行机制和文件格式，如果有兴趣自行汉化、修改汉化、帮助排错等，可以阅读。

## 目录

- [QuickLocalization使用](#QuickLocalization使用)
  - [我为什么要使用QL](#我为什么要使用QL)
  - [QL不能做什么？](#QL不能做什么？)
  - [QL使用指南](#QL使用指南)
- [进阶：QL运行机制和文件格式](#进阶：QL运行机制和文件格式)
  - [标准语言文件格式](#标准语言文件格式)
  - [官方接口MOD格式](#官方接口MOD格式)
  - [无语言文件的MOD](#无语言文件的MOD)
  - [无语言文件且未开源的MOD](#无语言文件且未开源的MOD)
  - [使用TTT语言接口的MOD](#使用TTT语言接口的MOD)


## QuickLocalization使用
+ Quick Localization（简称QL）最早由 **@magicskysword** 制作，是一个“外挂式”汉化工具，用于在其他MOD载入后，再外挂载入语言文件
+ 在[这里](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN/releases)可以找到最新QuickLocalization下载（亦支持通过 **UMM / ModFinder** 检测更新）
### 我为什么要使用QL
+ 使用外挂载入的方式，对于**没有语言文件的MOD**也能实现**不需要修改原MOD**即可汉化
+ 汉化文件单独存放。原 Mod 更新后，如果键发生变化，TTT 包可以利用名称和英文原文重新匹配。

+ 各个MOD的汉化文件可以集中在一起，方便管理
+ **游戏内一键检查与增量更新汉化包**：通过文件 SHA256 比对只下载变更文件，并支持“一键补全已装MOD缺失汉化”与多镜像自动切换
+ **自动检测未汉化MOD与反馈导出**：自动对比本地已安装的 UMM / Owlcat MOD，并提供“记录未汉化文本（用于反馈）”开关，方便向作者或汉化群反馈漏译内容
+ 可以**不需要重启游戏**就动态重载文本，帮助快速修正汉化错误和确认汉化效果
+ 可以快速修正汉化文本，不需要等待原作者合并汉化文件
+ 仅对游戏文本进行操作，不会对存档、引擎等进行任何修改，兼容性高
### QL不能做什么？
+ UMM 管理器本身、输入框以及未适配的自绘控件不在菜单汉化范围内。
+ 除已适配的设置菜单外，绕过游戏本地化接口的硬编码文本仍无法替换或录制。检测结果只代表扫描和游玩中观察到的词条。原 Mod 改了含义但保留原键时，仍需核对译文。

### QL使用指南

#### 安装和升级

1. 安装 Unity Mod Manager（UMM），退出游戏。在 UMM 中安装 `QuickLocalization-1.7.1.zip`。本体包含 DLL、`Info.json` 和 `config.json`。手改过镜像配置的玩家请先备份 `config.json`。
2. 使用离线译文时，将 `QuickLocalization-Packs-1.7.1.zip` 解压到临时目录，按需要将其中的 `QuickLocalization` 合并到游戏的 `Mods` 目录。只需安装对应原 Mod 的子目录，特别是带有修正性质的包。保留已有的自制文件，逐一比较同名文件后再决定是否替换。解压工具直接覆盖文件时，QL 无法拦截。
3. 确认路径是 `Mods/QuickLocalization/QuickLocalization.dll`，译文位于同级的 `Localization` 和 `TTTLocalization` 子目录。避免多套一层 QuickLocalization。
4. 进入游戏，选简体中文，按 `Ctrl+F10` 展开 QuickLocalization。查看顶部文件数、词条数和“设置与日志”。手动放入译文后点“重载汉化文本”，必要时重新打开游戏中的页面。

#### 更新汉化包

- 默认启动时检查更新，静默更新默认关闭。也可在“汉化包管理”点“检查更新”，再按已安装 Mod 筛选。首次使用在线包可先点“检测已装Mod汉化”，然后补全匹配到的缺失包。
- 远程清单取自已发布的仓库。使用本地新版译文时，服务器可能仍是旧版。出现“本地修改”时请先核对版本。无网络时仍能加载本地文件。
- 自动和批量更新跳过有本地修改的包。未曾同步的同名文件若与远端不同，也按本地修改保护。只有单包选择“覆盖”并再次确认，才会重下该包并替换同名文件；旧版保存在原文件旁的 `.bak` 文件中。
- 同步时按清单检查 SHA256，校验不通过会尝试下一镜像。单包全部文件通过后才写入。清单外的自制文件会保留。只有已成功同步、之后没有改动且上游已移除的旧文件，才会被清理。
- 需要回退时，退出游戏，先备份当前文件，再将对应备份还原到原文件名。不要把旧版本以 `.json` 为后缀留在加载目录内。

#### ModMenu 和 UMM 设置菜单（QL 1.7.1）

- **游戏选项 → 模组**。更新 ModMenu 包可补齐存档模组记录、依赖提示和启停按钮。要看战斗减负、随机装备、进阶职业扩展、神话法术重制的设置中文，还要更新各自的包。这些翻译使用普通游戏文本键。
- **UMM 齿轮**。本次新增 Expanded Content、Levelable Aivu、Mythic Arcanist、IsekaiMod、Spars Sorcerous Sundries 的设置译文。前两者的 ModKit 自绘复选框需要 1.7.1。

选择简体中文，更新对应的 TTT 汉化包，按 `Ctrl+F10` 打开 Base、Reworks 或 Flanking 的设置。更改译文后可重载，修改 TTT 规则后仍需重启游戏。1.6.0 不支持菜单汉化。

UMM 菜单译文跟随对应的在线包下载。自制译文可放在 `Mods/QuickLocalization/UMMLocalization` 或 `Custom`，使用 UTF-8 的 JSON 数组。键由 `UMM/`、原 Mod 的 Id、斜线和界面原文组成。不同 Mod 的同名选项互不影响。

```json
[
  { "Key": "UMM/TabletopTweaks-Base/Fixes", "zhCN": "规则修复" },
  { "Key": "UMM/ExampleMod/Uses: {0}/{1}", "zhCN": "次数：{0}/{1}" }
]
```

优先匹配原文，外层加粗和颜色标签会保留。数字可按出现顺序使用 `{0}`、`{1}` 等占位符。没有译文时保留原文。若要查漏，临时开启“记录未汉化文本”，展开对应菜单，再按下方步骤导出。动态标签可能包含个人信息，分享前请检查。

#### 查漏、反馈与自制译文

1. 打开“未汉化Mod检测与反馈”查看 UMM 和官方 Mod 的检测结果。静态扫描支持常见本地化 JSON 和嵌入资源。玩到未覆盖的内容时，可以临时打开“记录未汉化文本”，在简体中文下重现相关页面，再次检测。
2. 点击单个 Mod 的模板导出按钮，或导出完整 Markdown 报告和 JSON 模板。单包模板在 `Feedback`，整包导出在时间戳子目录。预览只列部分样本，模板会保留完整待译清单。分享前检查内容，工具不会自动发送反馈。
3. 将模板中的 `zhCN` 填好，保留原键、变量和标签。打开“生效译文”页，点“打开自制译文目录”，把标准数组格式的 JSON 放入 `Custom`。点击“重载汉化文本”，按键、译文或来源文件搜索，检查最后生效的文本。
4. 关闭录制后历史记录仍保存在 `Feedback/live_capture.json`。清空需再次确认。旧记录损坏时，下次成功保存会将原文件备份为 `.bak`。

## 进阶：QL运行机制和文件格式

QL 依次读取 `Localization`、`TTTLocalization`、`UMMLocalization`、`Custom` 下的 JSON，各目录内按路径排序。建议使用 UTF-8，允许 BOM。自制目录沿用标准数组格式，更新器不管理这里的文件。

```json
[
  { "Key": "Example.Name", "zhCN": "示例" },
  { "Key": "Example.Description", "zhCN": "获得 {0} 点加值。" }
]
```

只读取当前游戏语言对应的字段，缺失、空字符串和纯空白均跳过。多个包使用同一个键且译文不同时，优先匹配游戏中当前的英文原文，无法区分时取最后加载的版本。自制目录的非空译文始终优先。移走自制文件并重载即可撤回覆盖。切换语言时重新选择对应语言字段，禁用 QL 时还原底层文本。

例如 MediumClass 与 Mesmerist 复用了 `SurpriseStrike` 的名称和描述键，Cowboys&Demons 与 Swashbuckler 复用了 `Nimble.Description`。一个全局键只能显示一份文本。若原 Mod 同时使用这些键，建议在“生效译文”页核对来源，并按需放置相应的包。

保留原文的 `{0}`、`{name}`、`{g|Encyclopedia:...}`、`{/g}`、`<b>` 等标记。JSON 中用 `\n` 表示换行。制作只在简体中文生效的自制包时，只需保留 Key 和 zhCN。

+ 下面是想要自制汉化文件和修改汉化文件的说明。你可能会需要以下工具：
   + 加强型文本编辑器，比如**EmEditor**
   + JSON语法检查工具，比如**VScode**或者[在线校验](https://www.sojson.com/)
   + MOD反编译工具，比如[**dnSpy**](https://github.com/dnSpy/dnSpy)
### 标准语言文件格式
本部分适用于**有语言文件**，且使用**标准语言文件**接口的MOD  <br>
典型的代表是[Way of the Shield](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN#Way-of-the-shield)  <br>
这类MOD在MOD路径下有标准的语言文件，一般在**Localization**文件夹下，**enGB.json**为英文语言文件   <br>
打开后可以很明显看到，"**Key**"是文本的索引，而"**Value**"是文本内容<br>
实际上通过复制一份**enGB.json**，汉化内容，然后改名为**zhCN.json**即可实现汉化，不需要依赖QL  <br>
```
{

    "strings": [

		{
            "Key": "Empty", 
            "Value": ""
        },
		{
            "Key": "ModifierDescriptor_SoftCover",
            "Value": "Soft Cover"
        },
  ...
  	{
            "Key": "ShieldedMageFeature_Description", 
            "Value": "<i>You have learned how to cast spells from behind the safety of a shield.</i> \n<b>Benefit:</b> You reduce the {g|Encyclopedia:Spell_Fail_Chance}arcane spell failure{/g} of any shield you use by 15% (to a minimum of 0%)."
        },
        
	]	
}
```
也有一些MOD的语言文件是**单个文件**，内容同时包含中文和英文文本  <br>
这里"**Key**"是文本的索引，而"**enGB**"、"**zhCN**"是对应语言的文本内容  <br>
这类MOD可以直接将汉化文本写入"zhCN":后面，如果没有该行，也可以自行增加（注意格式标点）<br>
```
[
  {
    "Key": "DazingAssault.Name",
    "ProcessTemplates": false,
    "enGB": "Dazing Assault",
    "zhCN": "晕眩强袭",
    "ruRu": "Ошеломляющий натиск"
  },
  ...
]
```
+ 有些MOD发布时就自带了语言文件，有一些则需要**运行游戏一次后才会生成**  
+ 但是由于上述优点，依然建议使用QL实现汉化。也可以用QL来实现所见即所得的快速汉化制作汉化文件，然后放在原MOD文件夹使用或者提交作者

要实现此类汉化，Quick Localization所需语言文件格式如下：  
```
[  
  {  
    "Key": "索引1",  
    "zhCN": "汉化文本1",  
  },  
  ...
  {  
    "Key": "索引n",  
    "zhCN": "汉化文本n",  
  }  
]  
```
+ 一目了然，只需要**将“Key”和"zhCN"一一对应**，就能完成汉化。其中Key直接在原语言文件就能找到
+ 请注意汉化文件**最前面和最后面的[]**
+ 语言文件代码是**大小写敏感**的，请注意不要出错
+ 一般来说，将原始语言文件**复制一份**进行编辑最为简便。（注意你可能需要**修改文件头尾，或者将"Value"改为"zhCN"供QL识别**）
+ 复制后的文件语言文件可能还有一些额外信息，比如"ProcessTemplates"、"enGB"等，可能在其他语言下生效。制作专用中文补丁时可只保留 Key 和 zhCN
+ 你可以在[这里](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN/tree/main/QuickLocalization%E7%94%A8%E6%B1%89%E5%8C%96%E6%96%87%E6%9C%AC/Localization)找到很多QL语言文件的例子
+ 完成汉化文件准备(**注意编码格式用utf-8！**)后，将其放置在 **\Mods\QuickLocalization\Localization** 即可生效
+ 你可以随时修改汉化文件，然后在游戏中Ctrl+F10呼出菜单，在QL中选择重载文本，即可看到更新后效果（可能需要关闭一下游戏中界面再打开）
+ 建议校验一下汉化文件。如果汉化文件格式有误，QL本身也会报错提示错误位置

### 官方接口MOD格式
所谓官方接口MOD，就是指的**非UMM安装**，安装在Locallow文件夹中一类MOD，比如[HomebrewArchetypes](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN#HomebrewArchetypes)  
这类MOD**全部使用标准语言接口**，可以直接汉化  <br> 
也可以使用QL挂载，汉化方法参考上一章节即可  <br>

### 无语言文件的MOD
这类MOD**不会生成语言文件，也不会读取**<br>
但是我们依然可以**使用QL进行外挂汉化**<br>
典型例子如ToggleableThrowingWeapons(https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN#ToggleableThrowingWeapons)  <br>
要汉化此类MOD，你可能需要**少量的编程知识（一丁点就行）**  <br>
在[ToggleableThrowingWeapons的发布页](https://github.com/pheonix99/ToggleableThrowingWeapons)我们能直接看到其源代码文件  <br>
在[ModeSwitching.cs](https://github.com/pheonix99/ToggleableThrowingWeapons/blob/master/ToggleableThrowingWeapons/Content/ModeSwitching.cs)中可以找到下列代码  <br>
```
 var desc = LocalizationTool.CreateString("ThrowWeaponsToggle.Desc", "Use Daggers And Starknives As Ranged Weapons");
            var toglleCOnfig = ActivatableAbilityConfigurator.For(toggleBP).SetDisplayName(LocalizationTool.CreateString("ThrowWeaponsToggle.Name", "Throw Weapons")).SetDescription(desc).SetDescriptionShort(desc);
```
其中，**ThrowWeaponsToggle.Desc**即为**Key**，后面为其文本；下面则是**ThrowWeaponsToggle.Name**及其对应文本。<br>
那么只需要在QL汉化文件中将其一一对应，即可实现汉化，[示例](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN/blob/main/QuickLocalization%E7%94%A8%E6%B1%89%E5%8C%96%E6%96%87%E6%9C%AC/Localization/ToggleableThrowingWeapons/ToggleableThrowingWeapons.json)  <br>
+ 一般来说，将**MOD源文件**打包下载，然后使用支持多重文件内容搜索的**Powergrep**来查询文本比较迅捷
+ 不同MOD的写法并不一定一致，有的可能会用自行定义的其他方法来调用**CreateString**，甚至用循环变量来生成多条类似的文本，所以需要一定的代码阅读能力

### 无语言文件且未开源的MOD
还有一些MOD，不光没有语言文件，甚至也没有开源  <br>
所幸MOD本身的dll文件都没有加密，所以我们可以使用[反编译软件](https://github.com/dnSpy/dnSpy)直接打开dll文件来阅读代码实现汉化<br>
其实现方式参考上一节<br>
+ 因为dnSpy的分析能力比较好用，我甚至开源也喜欢用他来读代码我会说嘛
+ 本身我dnSpy也不怎么会用，就不在此献丑了

### 使用TTT语言接口的MOD
有大量基于TTT核心（TabletopTweaks-Core）的MOD（当然也包括TTT本身）使用的是TTT自带的语言系统  <br>
+ 但是并不是说需要TTT核心前置的MOD必定使用该系统<br>
这类MOD都自带语言文件，可以不依赖于QL实现汉化  <br>
但是恕我直言....这个语言系统简直就是**屎山**.....**建议全部改用QL挂载**  <br>
下面这是一个典型的使用TTT语言系统的MOD语言文件<br>
```
{
  "LocalizedStrings": [
    {
      "Key": "f9efdd62ab6e4956b59147e896d33a2f",
      "SimpleName": "AbundantPreparationFeature.Description",
      "ProcessTemplates": true,
      "enGB": "You've learned a way to increase the number of spells you can prepare per day.\nBenefit: You can prepare four more spells per day of 1st, 2nd, and 3rd levels each. This ability only affects arcanist spellbooks.",
      "ruRU": null,
      "deDE": null,
      "frFR": null,
      "zhCN": "你学会了增加每天可以准备的法术数量的方法。\n效果：你可以每天准备4个额外的1、2、3级法术。此能力只作用于奥能师法术书。",
      "esES": null
    },
  ...
  ]
}
```
和之前**标准语言文件格式**不同的是，这里我们需要注意三行  <br>
+ **"Key"** 是前面的**文本索引**
   + 你可能已经注意到，和**标准语言文件格式**不同的是，**TTT文件格式**的Key是一串**数字字母代码**
+ **"SimpleName"** 是MOD作者用来标明这个文本的用处的，此处我们称之为**文本名**
   + 你可能又已经注意到，此处的**文本名**和之前**标准语言文件格式**的 **"Key"** 类似
+ **"zhCN"** 是中文文本

TTT这个语言系统的本意可能是为了避免不同MOD间文本的冲突（比如两个MOD都做了aaa这个专长，但是效果不同，他们的描述 **"Key"** 都是aaa.Description就会导致冲突）  <br>
只要每条文本都拥有一个独立的**代码**，那就完全不会有此问题了  <br>
然而事与愿违，这实际上引起了更大的问题<br>

对于**标准语言文件格式**，直接使用**文本名**作为**Key**，每次MOD更新一般也只会加入新内容，或者偶尔修改一部分老内容<br>
而对于**TTT文件格式**最大的问题就是，不知道什么原理，每次**MOD更新后**，某一文本(比如"魔法飞弹")对应的 **"Key"(代码)** 都会**大量变化**  <br>
甚至不同人安装的MOD，其某一文本对应的 **"Key"(代码)** 都可能会 **不同**  <br>
这就导致每次MOD更新后，之前的**汉化文件都会部分失效**  <br>
由于Key看起来完全就是一串乱码不具备可读性，排查修复起来就会更为困难  <br>
例如旧版是  <br>
```
{
  "LocalizedStrings": [
    {
      "Key": "1112223331001",
      "SimpleName": "MagicMissle.Name",
      "ProcessTemplates": true,
      "enGB": "Magic Missle",
      "zhCN": "魔法飞弹",
    },
  ...
  ]
}
```
新版魔法飞弹对应的文本就可能会变成1112223444555  <br>
那你之前的汉化文件，当然就不能用了  <br>

而这还不是最糟糕的....  <br>
由于MOD汉化者也不可能每次都及时更新，当你更新MOD并启动后，MOD会发现，哎呀语言文件里怎么没有魔法飞弹需要的1112223444555呢....  <br>
没关系！我生成一个！<br>
于是你的语言文件就会变成这样：<br>
```
{
  "LocalizedStrings": [
    {
      "Key": "1112223331001",
      "SimpleName": "MagicMissle.Name",
      "ProcessTemplates": true,
      "enGB": "Magic Missle",
      "zhCN": "魔法飞弹",
    },
    {
      "Key": "1112223444555",
      "SimpleName": "MagicMissle.Name",
      "ProcessTemplates": true,
      "enGB": "Magic Missle",
      "zhCN": null,
    },
  ...
  ]
}
```
由于MOD源代码中并没有中文文本（其实应该做个读取旧文件自动更新的功能，但是TTT作者没做），新生成的文本中没有中文文本，汉化也就失效了  <br>
然后汉化者把1112223444555对应汉化做了后，下次他又变成1112223678909了 😢<br>

时至今日，当你打开[TabletopTweaks-Base](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN#TabletopTweaks-Base)或者[ExpandedContent2022](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN#ExpandedContent2022)的语言文件，你就会看到一座货真价实的**屎山**  <br>
大量不同版本的**重复文本**堆积在一起，让原语言文件大了几倍...维护也根本无从下手  <br>
你甚至不知道**哪个Key是对应正确的文本**<br>

所幸现在我们可以用QL**解决这个问题**<br>
特别注意，对于**TTT文件格式** MOD的QL外挂汉化，需要放置路径为 **\Mods\QuickLocalization\TTTLocalization**
其格式如下
```
{
  "ModPath":"ExampleMod/Localization/LocalizationPack.json",
  "LocalizedStrings": [
    {
      "Key": "1112223331001",
      "SimpleName": "MagicMissle.Name",
      "ProcessTemplates": true,
      "enGB": "Magic Missle",
      "zhCN": "魔法飞弹"
    }
  ]
}
```
- `ModPath` 为相对游戏 `Mods` 目录的原 Mod 语言文件路径，推荐用正斜杠。若指定的文件不存在，整包跳过并计入顶部统计。可在设置中开启警告。
- 复制原版的 `Key`、`SimpleName`、`enGB` 和 `ProcessTemplates`，将译文写入 `zhCN`。精确键优先。原文件同名条目有多种英文原文时，跨键映射需要英文也相符，避免不同描述串用一条译文。
- 原文件中的多个键即使共用同一名称，也可以分别翻译。若没有 `ModPath`，只按键加载，不做同名映射。
- [实际示例](https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN/blob/main/QuickLocalization%E7%94%A8%E6%B1%89%E5%8C%96%E6%96%87%E6%9C%AC/TTTLocalization/TomeOfTheFirebird/TomeOfTheFirebird.json)

## 本地构建与验证

在仓库根目录使用 PowerShell。运行时测试需 PowerShell 7.3 以上、本机游戏程序集及已安装 UMM。游戏路径不同时，给两个 PowerShell 脚本传入 `-WrathInstallDir`。

```powershell
python -X utf8 QuickLocalization/scripts/update_release_manifests.py --check
pwsh -NoProfile -File QuickLocalization/scripts/build-and-package.ps1
pwsh -NoProfile -File QuickLocalization/scripts/test-runtime.ps1
python -X utf8 update_info.py
python -X utf8 update_info.py --self-test
python -X utf8 update_info.py --offline-pack QuickLocalization/dist/QuickLocalization-Packs-1.7.1.zip
```

运行时测试在独立进程中加载游戏程序集，使用临时文件和模拟镜像。它不会启动游戏。发布前仍需在游戏内核对 UMM 布局、实际对话和切换语言后的页面刷新。
