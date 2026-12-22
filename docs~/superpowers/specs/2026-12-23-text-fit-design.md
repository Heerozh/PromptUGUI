# 文字放不下时怎么收：`autosize` 改界限，`<Btn>` 的字也能适配

> 状态：**已实现**。分支 `feat/text-fit`。
> 相关：`2026-10-12-font-floor-lint-design.md`（字号下限）；`2026-05-08-i18n-fonts-design.md`（多语言）。

## 1. 问题

界面按一种语言排好，换一种语言字就变长：中文 2 个字译成英文常有 8–12 个字母，宽度平均是原来的 1.5 倍上下。库里现有的两条出路都不好看：

- `<Text autosize="true">` 只压字宽、字号不动，最多压掉一半。超出 1.5 倍以上时字被压成一条缝，和旁边没压的字像两种字体。
- `<Btn>文字</Btn>` 的字没有任何适配：TMP 缺省折行，一行高的按钮里折出两行，上下都露在外面。作者能做的只有改成手写 `<Text>` 子节点。

## 2. 规则

`autosize="true"` = **压字宽最多 10 % → 缩字号最多到 80 % → 省略号**。前两步合起来收得下约 1.39 倍的超长（1 ÷ 0.9 ÷ 0.8），看上去还是同一种字；再长就是措辞的
问题，该改译文，界面老实地断在「…」上。

- **先压宽、后缩字号是 TMP 的固定次序**（`GenerateTextMesh` 里先看 `m_charWidthMaxAdj` 再看 `m_fontSizeMin`），改不了；上限压到 10 % 之后，先后几乎看不出来。
- **界限不开放成属性。** 需要更小的字就直接写小 `fontSize`（可以带语言变体：`fontSize.en="6"`），`autosize` 只兜底。
- **省略号是 `autosize` 的缺省收尾**；写了 `overflow` 的照写的来（顺序无关，C# 写的也算）。没写 `autosize` 的 `<Text>` 照旧溢出。
- 不写 `autosize` 的行为一律不变；`<Btn>` 缺省也不变（折行、不适配）。

`<Btn>` 加两个属性，只管自动 label：

| 属性 | 缺省 | 含义 |
|---|---|---|
| `wrap` | `true` | `false` = 不折行 |
| `autosize` | `false` | 同 `<Text>`；另外左右各留 0.3 em，字不贴着边框 |

一行高的按钮两个一起写：`wrap="false" autosize="true"`。只写 `autosize` 时先折行，折完还高出按钮才缩。放进按钮的 `<Style>` 里，整个工程一处开。

## 3. 实现

- `Controls/Internal/TextFit`：两种控件共用的开 / 关。
- **作者写的字号记在控件里，不从 TMP 读回来。** 适配完 TMP 把落到的字号写回 `fontSize`；以前 `fontSizeMin == fontSizeMax`，读回来碰巧是原值，放开下限之后每次
  ReSolve 都从上一次的结果再缩一轮，字越来越小。
- 写字号时先关 auto-size：开着的时候 TMP 的 `fontSize` setter 不更新 `m_fontSizeBase`（每次适配的起点）。
- **不折行的文字只按宽度适配。** TMP 对过高的字也会缩，以前字号锁死所以没影响；而比一行略矮的框很常见（字号 7 的字放在高 8 的框里，为了对齐基线）。
  给 TMP 一段负的上下 margin（1.5 em），高度就不参与了；加在对齐方式不看的那一侧（顶对齐加下面、底对齐加上面、居中两边都加），字的位置一点不动。折行的段落照旧按高度适配。
- `<Btn>` 的两个值先记着、有 label 时才落：样式常由文字钮和图标钮共用，写属性不该给图标钮建出一个空 TMP。

## 4. 影响

- 已经写了 `autosize` 的 `<Text>`：超出 1.39 倍的从「压扁」变成省略号；其余的压得更少、字号可能小一点。
- 写了 `autosize` 但没写 `wrap="false"` 的单行字：框比一行矮（`height` 小于字号 × 字体行高）会被缩小，补上 `wrap="false"`。
- `PUI-FONT-FLOOR` 按声明的字号查，不算 `autosize` 可能缩掉的两成。

## 5. 测试

`Tests/EditMode/Controls/TextFitTests.cs`；`Tests/PlayMode/Controls/TextTests.cs` 里三条旧断言改成新界限。
