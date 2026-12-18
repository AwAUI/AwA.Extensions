using System.Text;
using System.Text.RegularExpressions;

namespace AwaUiStudio.Diagnostics;

/// <summary>Where an AW diagnostic comes from.</summary>
public enum DiagnosticOrigin
{
    Runtime,
    Analyzer,
    Css,
    Accessibility,
    Markup,
    Tailwind,
}

/// <summary>One AWxxxx code: what it means, why it happens and how to fix it, in English and Chinese.</summary>
public sealed record DiagnosticEntry(
    string Code,
    DiagnosticOrigin Origin,
    string Severity,
    string TitleEn,
    string TitleZh,
    string CauseEn,
    string CauseZh,
    string FixEn,
    string FixZh,
    string? Example = null)
{
    public string Title => Text.L(TitleEn, TitleZh);
    public string Cause => Text.L(CauseEn, CauseZh);
    public string Fix => Text.L(FixEn, FixZh);

    public string OriginLabel => Origin switch
    {
        DiagnosticOrigin.Runtime => Text.L("runtime", "运行时"),
        DiagnosticOrigin.Analyzer => Text.L("C# analyzer / source generator", "C# 分析器 / 源生成器"),
        DiagnosticOrigin.Css => Text.L("CSS engine", "CSS 引擎"),
        DiagnosticOrigin.Accessibility => Text.L("accessibility analyzer", "无障碍分析器"),
        DiagnosticOrigin.Markup => Text.L(".awaui markup compiler", ".awaui 标记编译器"),
        _ => "Tailwind",
    };

    /// <summary>Markdown for hovers and the explain document.</summary>
    public string ToMarkdown(bool heading = true)
    {
        var sb = new StringBuilder();
        if (heading)
            sb.Append("### ").Append(Code).Append(" — ").Append(Title).Append("\n\n");
        else
            sb.Append("**").Append(Code).Append("** — ").Append(Title).Append("\n\n");
        sb.Append('*').Append(OriginLabel).Append(" · ").Append(Severity).Append("*\n\n");
        sb.Append("**").Append(Text.L("Why", "原因")).Append("**: ").Append(Cause).Append("\n\n");
        sb.Append("**").Append(Text.L("Fix", "修复")).Append("**: ").Append(Fix).Append('\n');
        if (Example is not null)
            sb.Append("\n```\n").Append(Example).Append("\n```\n");
        return sb.ToString();
    }
}

/// <summary>The AW diagnostics encyclopedia (codes defined across the AwAUI compiler, CSS engine, analyzers and runtime).</summary>
public static partial class DiagnosticCatalog
{
    public static IReadOnlyList<DiagnosticEntry> All { get; } =
    [
        new("AW0001", DiagnosticOrigin.Runtime, "error",
            "Exception in a component phase", "组件阶段异常",
            "A component threw during build, layout, an event handler or an effect. The nearest ErrorBoundary shows its fallback; without one the error reaches the root.",
            "组件在 Build、布局、事件处理或副作用阶段抛出了异常。最近的 ErrorBoundary 会显示后备界面；没有时异常会传到根节点。",
            "Read the exception in the session log, fix the throwing code, and wrap risky subtrees in an ErrorBoundary.",
            "在会话日志中查看异常，修复抛出异常的代码；对有风险的子树包一层 ErrorBoundary。"),
        new("AW1001", DiagnosticOrigin.Analyzer, "warning",
            "Component assigns its own Props", "组件内部给自己的 Props 赋值",
            "Props are owned by the parent and are overwritten every time the parent rebuilds, so the assignment is lost.",
            "Props 由父组件传入，父组件每次重建都会覆盖它们，赋值会丢失。",
            "Keep internal values in a [State] property and leave Props read-only inside the component.",
            "把内部值放进 [State] 属性，组件内部只读取 Props。"),
        new("AW1003", DiagnosticOrigin.Analyzer, "warning",
            "Collection state mutated in place", "原地修改集合状态",
            "Mutating a List held in State does not notify the reactive system, so nothing rebuilds.",
            "原地修改 State 中的 List 不会通知响应式系统，界面不会更新。",
            "Replace the whole collection: Update(l => l.Append(x).ToList()).",
            "整体替换集合：Update(l => l.Append(x).ToList())。"),
        new("AW1004", DiagnosticOrigin.Analyzer, "warning",
            "Component in a dynamic list has no Key", "动态列表中的组件子项缺少 Key",
            "Components created in a loop or Select are matched by position; inserting or removing items moves state and focus to the wrong item.",
            "循环或 Select 中创建的组件按位置匹配；插入或删除项会把状态和焦点错配到别的项上。",
            "Set a stable Key (for example the item id) on each component created in the loop.",
            "给循环中创建的每个组件设置稳定的 Key（例如数据项 id）。"),
        new("AW1005", DiagnosticOrigin.Runtime, "error",
            "Component rebuild loop", "组件循环重建",
            "The component was marked dirty again during its own Build for several frames in a row, so AwAUI stopped rebuilding it.",
            "组件连续多帧在自己的 Build 阶段被再次标脏，AwAUI 已停止重建它。",
            "Do not write State inside Build(); move the write to an event handler or an effect.",
            "不要在 Build() 中写 State；把写操作移到事件处理或副作用中。"),
        new("AW1006", DiagnosticOrigin.Analyzer, "warning",
            "Component class is not partial", "组件类没有声明为 partial",
            "The source generator cannot add PropsEqual/AdoptProps, so the component's Props are not updated when its parent rebuilds.",
            "源生成器无法生成 PropsEqual/AdoptProps，父组件重建时该组件的 Props 不会更新。",
            "Declare the component as 'partial class'.", "把组件声明为 partial class。"),
        new("AW1007", DiagnosticOrigin.Analyzer, "warning",
            "Containing type of a nested component is not partial", "嵌套组件的外层类型不是 partial",
            "A nested component can only get generated Props glue when every containing type is partial.",
            "只有所有外层类型都是 partial，嵌套组件才能生成 Props 胶水代码。",
            "Mark the containing types partial too.", "把外层类型也声明为 partial。"),
        new("AW1008", DiagnosticOrigin.Runtime, "warning",
            "Duplicate Key among siblings", "同级节点中出现重复的 Key",
            "Two siblings share a Key; the later one is remounted and loses its state.",
            "两个同级节点使用了相同的 Key，后出现的节点会被重新挂载并丢失状态。",
            "Make keys unique among siblings (use the item id, not the display text).",
            "保证同级 Key 唯一（用数据项 id，不要用显示文本）。"),
        new("AW1009", DiagnosticOrigin.Analyzer, "warning",
            "File-local component cannot get Props glue", "file 局部组件无法生成 Props 胶水",
            "A 'file' type keeps all partial declarations in one file, so the generator cannot add PropsEqual/AdoptProps.",
            "file 类型的 partial 声明必须都在同一文件中，生成器无法补充 PropsEqual/AdoptProps。",
            "Remove the 'file' modifier, or write PropsEqual/AdoptProps by hand.", "去掉 file 修饰符，或手写 PropsEqual/AdoptProps。"),
        new("AW1010", DiagnosticOrigin.Analyzer, "warning",
            "[State] backing field accessed directly", "直接读写 [State] 后备字段",
            "Reading or writing the backing field bypasses dependency tracking and change notification.",
            "直接读写后备字段会绕过依赖跟踪和变更通知。",
            "Use the generated property instead of the field.", "改用生成的属性，不要直接访问字段。"),
        new("AW1011", DiagnosticOrigin.Analyzer, "warning",
            "[Motion] state read in Build()", "Build() 中读取了 [Motion] 高频状态",
            "Motion values change every animation frame; reading them on the structural path of Build() rebuilds the virtual tree at frame rate.",
            "Motion 值每个动画帧都在变；在 Build() 的结构路径中读取会导致按帧率重建虚拟树。",
            "Read [Motion] properties inside a BindVisual callback.", "在 BindVisual 回调中读取 [Motion] 属性。"),
        new("AW1013", DiagnosticOrigin.Analyzer, "warning",
            "Type with reactive attributes is not partial", "包含响应式特性的类型不是 partial",
            "[State], [Motion] and [Computed] accessors are generated, which requires a partial type.",
            "[State]、[Motion]、[Computed] 的访问器由生成器生成，类型必须是 partial。",
            "Declare the type 'partial'.", "把类型声明为 partial。"),
        new("AW1014", DiagnosticOrigin.Analyzer, "error",
            "Unsupported [Motion] target", "[Motion] 特性目标不受支持",
            "[Motion] only supports animatable value types on instance properties of components.",
            "[Motion] 只支持组件实例属性上的可动画值类型。",
            "Use a supported numeric, color or vector type, or switch to [State].", "改用受支持的数值、颜色或向量类型，或改为 [State]。"),
        new("AW2001", DiagnosticOrigin.Css, "warning",
            "Undefined class", "未定义的 class",
            "The class is not defined in any stylesheet the component can see.",
            "组件可见的样式表中都没有定义这个 class。",
            "Fix the spelling, define the class, or import the stylesheet that defines it.", "修正拼写、定义该 class，或引入定义它的样式表。"),
        new("AW2002", DiagnosticOrigin.Css, "warning",
            "Unsupported CSS property", "不支持的 CSS 属性",
            "The AwAUI style engine does not implement this property; the declaration has no effect.",
            "AwAUI 样式引擎没有实现这个属性，该声明不生效。",
            "Use a supported property (completion lists them) or achieve the effect with layout primitives.", "换成受支持的属性（补全会列出），或用布局原语实现。"),
        new("AW2003", DiagnosticOrigin.Css, "error",
            "Invalid CSS value", "无效的 CSS 值",
            "The value does not parse for this property, so the declaration is dropped.",
            "该属性无法解析这个值，声明被丢弃。",
            "Check units and keywords; hover the property for its accepted syntax.", "检查单位和关键字；悬停属性可查看可接受的语法。"),
        new("AW2004", DiagnosticOrigin.Css, "warning",
            "Unsupported selector", "不支持的选择器",
            "The selector uses an unknown or unsupported pseudo-class, pseudo-element or feature; per spec the whole rule is dropped.",
            "选择器使用了未知或不支持的伪类、伪元素或特性；按规范整条规则被丢弃。",
            "Rewrite the selector with supported features or split the rule.", "改用受支持的特性重写选择器，或拆分规则。"),
        new("AW2005", DiagnosticOrigin.Css, "warning",
            "Unsupported at-rule", "不支持的 at 规则",
            "At-rules such as @supports or @container are kept but have no effect.",
            "@supports、@container 等 at 规则会被保留但不生效。",
            "Use @media or component state instead.", "改用 @media 或组件状态。"),
        new("AW2006", DiagnosticOrigin.Css, "error",
            "Invalid selector", "选择器语法错误",
            "The selector has a syntax error, so its rule is dropped.", "选择器有语法错误，所在规则被丢弃。",
            "Fix the selector syntax.", "修正选择器语法。"),
        new("AW2007", DiagnosticOrigin.Css, "warning",
            "Invalid media query", "无效的媒体查询",
            "An invalid query is treated as 'not all', or it uses an unsupported media feature.",
            "无效的查询按规范视为 not all，或者使用了不支持的媒体特性。",
            "Fix the query; prefer width/height, prefers-color-scheme and resolution features.", "修正查询；优先使用 width/height、prefers-color-scheme、resolution 等特性。"),
        new("AW2008", DiagnosticOrigin.Css, "error / warning",
            "CSS syntax error", "CSS 语法错误",
            "Tokenizing or rule structure failed; CSS Syntax 3 error recovery skipped part of the stylesheet.",
            "分词或规则结构出错，按 CSS Syntax 3 的错误恢复跳过了部分样式表。",
            "Look for a missing brace, semicolon or quote near the reported position.", "在报告位置附近检查缺失的花括号、分号或引号。"),
        new("AW2009", DiagnosticOrigin.Css, "error / warning",
            "Invalid at-rule prelude or position", "at 规则的序言或位置无效",
            "For example @import after other rules; the at-rule is dropped.", "例如 @import 出现在其他规则之后；该规则被丢弃。",
            "Move the at-rule to a valid position or fix its prelude.", "把 at 规则移到合法位置，或修正其序言。"),
        new("AW2010", DiagnosticOrigin.Css, "error / warning",
            "Misplaced declaration", "声明位置错误",
            "A declaration appears where declarations are not allowed (for example directly in a top-level @media block) or in a form not allowed there (such as !important in keyframes).",
            "声明出现在不允许声明的位置（如顶层 @media 块内），或形式不被允许（如关键帧中的 !important）。",
            "Wrap the declaration in a rule with a selector, or remove the disallowed form.", "把声明放进带选择器的规则里，或去掉不允许的写法。"),
        new("AW2011", DiagnosticOrigin.Css, "error",
            "Misplaced rule", "规则位置错误",
            "A rule is nested where nesting is not allowed (for example inside @font-face); it is dropped.",
            "规则嵌套在不允许嵌套的位置（如 @font-face 块内），被丢弃。",
            "Move the rule out of the block.", "把规则移出该块。"),
        new("AW3001", DiagnosticOrigin.Accessibility, "warning",
            "Image without alternative text", "图片缺少替代文本",
            "Screen readers have no accessible name for the image.", "屏幕阅读器无法获得这张图片的无障碍名称。",
            "Add alt=\"...\" (or alt=\"\" for purely decorative images).", "添加 alt=\"...\"（纯装饰图片用 alt=\"\"）。"),
        new("AW4001", DiagnosticOrigin.Markup, "error",
            "Unclosed tag or mismatched end tag", "标签未闭合或结束标签不匹配",
            "An element was not closed, or its end tag does not match the open element.",
            "元素没有闭合，或结束标签与打开的元素不匹配。",
            "Close the element (<Tag>...</Tag> or <Tag />) and check nesting.", "闭合元素（<Tag>...</Tag> 或 <Tag />）并检查嵌套。"),
        new("AW4002", DiagnosticOrigin.Markup, "error",
            "Unknown element", "未知元素",
            "The lower-case tag is not a built-in element, and no component with that name is in scope.",
            "该小写标签不是内建元素，作用域中也没有同名组件。",
            "Fix the tag name, or use the PascalCase name of a component (add its @using).", "修正标签名，或使用组件的 PascalCase 名称（加上对应 @using）。"),
        new("AW4003", DiagnosticOrigin.Markup, "error",
            "Unknown attribute", "未知属性",
            "The built-in element has no such attribute.", "内建元素上没有这个属性。",
            "Fix the attribute name (completion lists the valid ones), or use a data-* attribute.", "修正属性名（补全会列出可用属性），或改用 data-* 属性。"),
        new("AW4004", DiagnosticOrigin.Markup, "error",
            "Invalid attribute value", "属性值无效",
            "The value cannot be converted to the attribute's type.", "属性值无法转换为目标类型。",
            "Use a value of the expected type, or bind an expression: attr=\"@value\".", "使用期望类型的值，或绑定表达式：attr=\"@value\"。"),
        new("AW4005", DiagnosticOrigin.Markup, "error",
            "Duplicate attribute", "重复的属性",
            "The same attribute is set twice on one element.", "同一元素上重复设置了同一属性。",
            "Remove one of them (merge classes into a single class attribute).", "删掉其中一个（多个 class 合并为一个 class 属性）。"),
        new("AW4006", DiagnosticOrigin.Markup, "error",
            "Unbalanced expression or code block", "表达式或代码块定界符不配对",
            "A '(', '{' or '@{' is not closed.", "某个 (、{ 或 @{ 没有闭合。",
            "Close the delimiter; check strings containing braces.", "补全定界符；检查包含花括号的字符串。"),
        new("AW4007", DiagnosticOrigin.Markup, "error",
            "Unknown or misplaced directive", "未知指令或指令位置错误",
            "The @directive is not recognized or appears where it is not allowed (for example @using after markup).",
            "@指令无法识别，或出现在不允许的位置（例如 @using 出现在标记之后）。",
            "Use a known directive (@using, @inherits, @implements, @code, @bind, @key, ...) at the top of the file.", "在文件顶部使用已知指令（@using、@inherits、@implements、@code、@bind、@key 等）。"),
        new("AW4008", DiagnosticOrigin.Markup, "warning",
            "Missing @key in a loop", "循环内缺少 @key",
            "Elements or components produced by @foreach are matched by position; reordering loses state and focus.",
            "@foreach 生成的元素或组件按位置匹配，重新排序会丢失状态和焦点。",
            "Add @key=\"item.Id\" to the repeated element.", "给重复的元素加上 @key=\"item.Id\"。",
            "@foreach (var todo in Todos)\n{\n    <TodoRow @key=\"todo.Id\" Item=\"todo\" />\n}"),
        new("AW4009", DiagnosticOrigin.Markup, "error",
            "Invalid @bind", "@bind 无效",
            "The target does not support two-way binding, or @bind conflicts with an explicit value/event attribute.",
            "目标不支持双向绑定，或 @bind 与显式的值/事件属性冲突。",
            "Bind a settable [State] property, and drop the explicit value/onchange attributes.", "绑定可写的 [State] 属性，并去掉显式的值/onchange 属性。"),
        new("AW4010", DiagnosticOrigin.Markup, "error",
            "Invalid <style> block", "样式块无效",
            "The component's <style> block is malformed or placed where it is not allowed.", "组件的 <style> 块格式错误或位置不允许。",
            "Keep a single <style> block at the top level of the file.", "在文件顶层只保留一个 <style> 块。"),
        new("AW4011", DiagnosticOrigin.Markup, "error",
            "File name is not a valid class name", "文件名不是合法的 C# 类名",
            "Each .awaui file compiles to a class named after the file.", "每个 .awaui 文件会编译成以文件名命名的类。",
            "Rename the file to a PascalCase identifier (TodoList.awaui).", "把文件重命名为 PascalCase 标识符（如 TodoList.awaui）。"),
        new("AW4012", DiagnosticOrigin.Markup, "error / warning",
            "Not supported by the runtime yet", "运行时尚未支持",
            "The language allows this element, event or attribute behavior, but the AwAUI.UI runtime does not implement it yet. Elements and events are errors (no code generated); attributes pass through as custom attributes.",
            "语言允许该元素、事件或属性行为，但 AwAUI.UI 运行时尚未实现。元素与事件为错误（不生成代码）；属性按自定义属性透传。",
            "Use a supported alternative, or upgrade AwAUI.", "改用受支持的替代写法，或升级 AwAUI。"),
        new("AW4013", DiagnosticOrigin.Markup, "error",
            "Incomplete member access", "不完整的成员访问",
            "An implicit expression ends with a dangling '.', '?.' or '!.' (usually mid-typing).",
            "隐式表达式以悬空的 .、?. 或 !. 结尾（通常是正在输入）。",
            "Finish the member name.", "补全成员名。"),
        new("AW5001", DiagnosticOrigin.Tailwind, "error",
            "Tailwind entry stylesheet failed to compile", "Tailwind 入口样式表无法编译",
            "The stylesheet referenced by awaui.json could not be compiled, so no utilities are generated.",
            "awaui.json 引用的样式表无法编译，不会生成任何工具类。",
            "Open the stylesheet and fix the reported CSS error (often an @import or @theme block).", "打开该样式表，修复报告的 CSS 错误（常见于 @import 或 @theme 块）。"),
        new("AW5002", DiagnosticOrigin.Tailwind, "warning",
            "Unknown Tailwind class", "未知的 Tailwind 类名",
            "A class in class=\"...\" looks like a utility but the stylesheet cannot generate it (unknown utility, value or variant).",
            "class 属性中的类名像工具类，但样式表无法为它生成样式（未知的工具、取值或变体）。",
            "Fix the spelling or add the token to @theme.", "修正拼写，或在 @theme 中补充对应的设计令牌。"),
        new("AW5003", DiagnosticOrigin.Tailwind, "info",
            "Tailwind class is overridden", "Tailwind 类被覆盖",
            "Two utilities set the same property; the later one wins and the earlier class has no effect.",
            "两个工具类设置了同一属性，后者生效，前者没有作用。",
            "Remove the overridden class.", "删除被覆盖的类。"),
    ];

    private static readonly Dictionary<string, DiagnosticEntry> ByCode =
        All.ToDictionary(static e => e.Code, StringComparer.OrdinalIgnoreCase);

    public static DiagnosticEntry? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code.Trim(), out var entry) ? entry : null;

    [GeneratedRegex(@"\bAW\d{4}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    /// <summary>The AW code under <paramref name="column"/> in <paramref name="line"/>, if any.</summary>
    public static (DiagnosticEntry Entry, int Start, int End)? FindAt(string line, int column)
    {
        foreach (Match match in CodePattern().Matches(line))
        {
            if (column >= match.Index && column <= match.Index + match.Length && Find(match.Value) is { } entry)
                return (entry, match.Index, match.Index + match.Length);
        }
        return null;
    }

    /// <summary>A complete encyclopedia page grouped by origin.</summary>
    public static string ToMarkdownDocument()
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(Text.L("AwAUI diagnostics (AWxxxx)", "AwAUI 诊断代码（AWxxxx）")).Append("\n\n");
        foreach (var group in All.GroupBy(static e => e.Origin))
        {
            sb.Append("## ").Append(group.First().OriginLabel).Append("\n\n");
            foreach (var entry in group)
                sb.Append(entry.ToMarkdown()).Append('\n');
        }
        return sb.ToString();
    }
}
