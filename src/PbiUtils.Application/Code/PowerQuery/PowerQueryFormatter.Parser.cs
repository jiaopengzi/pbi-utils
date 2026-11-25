// FilePath    : pbi-utils\src\PbiUtils.Application\Code\PowerQuery\PowerQueryFormatter.Parser.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 本地 M 表达式和类型结构解析, 保留广义标识符中的语义空白.

namespace PbiUtils.Application.Code.PowerQuery;

public static partial class PowerQueryFormatter
{
    /// <summary>只分析格式化所需语法; 不求值, 不验证函数或数据源是否存在.</summary>
    private sealed class Parser(string source, IReadOnlyList<Token> tokens, CancellationToken cancellationToken)
    {
        private static readonly HashSet<string> Reserved = new("and as each else error false if in is let meta not null or otherwise section shared then true try type".Split(' '), StringComparer.Ordinal);
        private int position;
        private int depth;
        internal Dictionary<int, string> ProtectedGaps { get; } = [];
        internal List<string> Names { get; } = [];

        /// <summary>完整消费表达式或 section 文档, 不接受被忽略的尾部语法.</summary>
        internal Node Parse()
        {
            if (At("section")) return Section();
            var root = Expression();
            if (root.Kind == "record" && At("section"))
            {
                RequireAttributes(root);
                var section = Section();
                return new("attributedSection", root.Start, section.End, [root, section]);
            }
            if (!Done) throw Invalid();
            return root;
        }

        /// <summary>从 section 关键字读到最后一个成员的分号, 保留各成员可选的属性记录.</summary>
        private Node Section()
        {
            var start = Take("section");
            Identifier();
            Take(";");
            var members = new List<Node>();
            while (!Done)
            {
                var memberStart = Current;
                var children = new List<Node>();
                if (At("[")) children.Add(RequireAttributes(Record()));
                _ = Match("shared");
                Identifier();
                Take("=");
                children.Add(Expression());
                Take(";");
                members.Add(new("member", memberStart, position, children));
            }
            return new("section", start, position, members);
        }

        /// <summary>节和成员属性只允许字面量记录; 普通表达式文档的记录字段仍接受任意表达式.</summary>
        private Node RequireAttributes(Node record)
            => record.Kind == "record" && IsAttributeLiteral(record) ? record : throw Invalid();

        /// <summary>核验已解析的属性值, 允许列表和记录内嵌字面量, 拒绝选择器、引用和运算.</summary>
        private bool IsAttributeLiteral(Node node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return node.Kind switch
            {
                "record" => node.Children.All(field => IsAttributeLiteral(field.Children[1])),
                "list" => node.Children.All(IsAttributeLiteral),
                "atom" => tokens[node.Start].Kind is TokenKind.Number or TokenKind.Text
                    || tokens[node.Start].Text is "null" or "true" or "false" or "#nan" or "#infinity",
                _ => false
            };
        }

        /// <summary>Pratt 解析保留原始运算符次序; 同优先级链平铺以避免长链递归耗尽栈.</summary>
        private Node Expression(int minimumPrecedence = 0)
        {
            Enter();
            try
            {
                var left = Prefix();
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var precedence = Precedence(Text);
                    if (precedence < minimumPrecedence) break;
                    var operation = Text;
                    Advance();
                    var right = operation is "as" or "is" ? Type() : Expression(precedence + 1);
                    var kind = "binary" + precedence;
                    if (left.Kind == kind && left.Children is List<Node> chain)
                    {
                        chain.Add(right);
                        left = left with { End = right.End };
                    }
                    else left = new(kind, left.Start, right.End, new List<Node> { left, right });
                }
                return left;
            }
            finally { depth--; }
        }

        /// <summary>解析流程表达式, 前缀与原子; 后缀访问交给统一路径处理.</summary>
        private Node Prefix()
        {
            var start = Current;
            if (Match("let"))
            {
                var bindings = new List<Node>();
                do
                {
                    var bindingStart = Current;
                    Identifier();
                    Take("=");
                    var value = Expression();
                    bindings.Add(new("binding", bindingStart, value.End, [value]));
                } while (Match(","));
                var separator = Take("in");
                bindings.Add(Expression());
                return new("let", start, position, bindings, separator);
            }
            if (Match("if"))
            {
                var condition = Expression();
                Take("then");
                var whenTrue = Expression();
                var separator = Take("else");
                var whenFalse = Expression();
                return new("if", start, position, [condition, whenTrue, whenFalse], separator);
            }
            if (Match("each"))
            {
                var child = Expression();
                return new("each", start, child.End, [child]);
            }
            if (Match("try"))
            {
                var values = new List<Node> { Expression() };
                if (Match("otherwise") || Match("catch")) values.Add(Expression());
                return new("try", start, position, values);
            }
            if (At("+") || At("-") || At("not") || At("@") || At("error"))
            {
                Advance();
                var value = Expression(10);
                return new("unary", start, value.End, [value]);
            }
            if (Match("type"))
            {
                var type = Type();
                return Postfix(new("type", start, type.End, [type]));
            }
            if (At("("))
            {
                var function = IsFunction();
                Advance();
                if (function)
                {
                    var parameters = new List<Node>();
                    if (!At(")"))
                        do
                        {
                            var parameterStart = Current;
                            _ = Match("optional");
                            Identifier();
                            var type = Match("as") ? Type() : null;
                            parameters.Add(new("parameter", parameterStart, position, type is null ? [] : [type]));
                        } while (Match(","));
                    Take(")");
                    var arguments = new Node("parameters", start, position, parameters);
                    var children = new List<Node> { arguments };
                    if (Match("as")) children.Add(Type());
                    var arrow = Take("=>");
                    children.Add(Expression());
                    return new("function", start, position, children, arrow);
                }
                var nested = Expression();
                Take(")");
                return Postfix(new("parentheses", start, position, [nested]));
            }
            if (At("[")) return Postfix(Record());
            if (Match("{")) return Postfix(Sequence("list", start, "}", false));
            if (Match("...")) return Postfix(new("atom", start, position, []));
            if (Current < tokens.Count && (tokens[Current].Kind is TokenKind.Number or TokenKind.Text or TokenKind.Verbatim or TokenKind.QuotedName
                || tokens[Current].Kind == TokenKind.Word && (!Reserved.Contains(Text) || Text is "true" or "false" or "null")))
            {
                Advance();
                if (IsIdentifier(tokens[start]) && Match("!")) Identifier();
                return Postfix(new("atom", start, position, []));
            }
            throw Invalid();
        }

        /// <summary>按闭括号后的结构确定函数头, 不将括号表达式或类型断言误识别为函数.</summary>
        private bool IsFunction()
        {
            var nesting = 0;
            for (var index = Current; index < tokens.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsComment(tokens[index])) continue;
                if (tokens[index].Text == "(") nesting++;
                else if (tokens[index].Text == ")" && --nesting == 0)
                {
                    var next = Next(index + 1);
                    if (next < tokens.Count && tokens[next].Text == "=>") return true;
                    if (next >= tokens.Count || tokens[next].Text != "as") return false;
                    // 返回类型可能携带括号和 metadata; 嵌套内的箭头不算当前函数头.
                    var saved = position;
                    try
                    {
                        position = next + 1;
                        _ = Type();
                        return At("=>");
                    }
                    finally { position = saved; }
                }
            }
            return false;
        }

        /// <summary>按源码顺序返回调用、项目访问和字段选择/投影; 平铺连续后缀使布局和复核的栈深只随实际嵌套增长.</summary>
        private Node Postfix(Node value)
        {
            List<Node>? chain = null;
            while (!Done)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 普通限定名称已作为一个原始词元扫描; 点号不能跨空白或接到字符串上.
                var start = Current;
                Node suffix;
                if (Match("(")) suffix = Sequence("arguments", start, ")", false);
                else if (At("[")) suffix = Selector();
                else if (Match("{"))
                {
                    var item = Expression();
                    Take("}");
                    _ = Match("?");
                    suffix = new("item", start, position, [item]);
                }
                else break;
                (chain ??= [value]).Add(suffix);
            }
            return chain is null ? value : new("postfix", value.Start, position, chain);
        }

        /// <summary>返回逗号分隔的列表、调用参数或类型序列; 仅列表值允许两个完整表达式组成范围, 缺少端点或尾项则拒绝.</summary>
        private Node Sequence(string kind, int start, string closing, bool types)
        {
            var children = new List<Node>();
            if (!At(closing))
                do
                {
                    var item = types ? Type() : Expression();
                    if (!types && kind == "list" && Match(".."))
                    {
                        var last = Expression();
                        item = new("range", item.Start, last.End, [item, last]);
                    }
                    children.Add(item);
                } while (Match(","));
            Take(closing);
            return new(kind, start, position, children);
        }

        /// <summary>记录字段和隐式字段选择共用方括号, 由等号明确区分.</summary>
        private Node Record()
        {
            var start = Take("[");
            if (Match("]")) return new("record", start, position, []);
            if (At("["))
            {
                position = start;
                return Selector();
            }
            var name = FieldName();
            if (!Match("="))
            {
                Take("]");
                _ = Match("?");
                return new("selector", start, position, [name]);
            }
            var children = new List<Node>();
            while (true)
            {
                var value = Expression();
                children.Add(new("field", name.Start, value.End, [name, value]));
                if (!Match(",")) break;
                name = FieldName();
                Take("=");
            }
            Take("]");
            return new("record", start, position, children);
        }

        /// <summary>显式字段访问只允许名称, 投影中的每个名称拥有独立方括号.</summary>
        private Node Selector()
        {
            var start = Take("[");
            var fields = new List<Node>();
            if (At("["))
            {
                do
                {
                    var fieldStart = Take("[");
                    var name = FieldName();
                    Take("]");
                    fields.Add(new("selector", fieldStart, position, [name]));
                } while (Match(","));
            }
            else fields.Add(FieldName());
            Take("]");
            _ = Match("?");
            return new("selector", start, position, fields);
        }

        /// <summary>字段名是单个 quoted 标识符或仅以普通空格连接的广义名称; 记录原文以核对布局后的引用.</summary>
        private Node FieldName()
        {
            var start = Current;
            if (Done || tokens[start].Kind is not (TokenKind.QuotedName or TokenKind.Word or TokenKind.Number)) throw Invalid();
            Advance();
            if (tokens[start].Kind != TokenKind.QuotedName)
            {
                while (!Done && tokens[Current].Kind is TokenKind.Word or TokenKind.Number)
                {
                    var next = Current;
                    var gap = source.AsSpan(tokens[position - 1].End, tokens[next].Start - tokens[position - 1].End);
                    if (gap.ContainsAnyExcept(' ')) throw Invalid();
                    ProtectedGaps[next] = gap.ToString();
                    Advance();
                }
            }
            Names.Add(source[tokens[start].Start..tokens[position - 1].End]);
            return new("name", start, position, []);
        }

        /// <summary>支持 nullable, 记录/列表/表/函数类型及带 metadata 的括号类型表达式.</summary>
        private Node Type()
        {
            Enter();
            try
            {
                var start = Current;
                if (Match("nullable"))
                {
                    var child = Type();
                    return new("nullable", start, position, [child]);
                }
                if (Match("("))
                {
                    var expression = Expression();
                    Take(")");
                    return new("parentheses", start, position, [expression]);
                }
                if (At("[") || At("table") && Next(Current + 1) < tokens.Count && tokens[Next(Current + 1)].Text == "[")
                {
                    _ = Match("table");
                    var recordStart = Take("[");
                    var fields = new List<Node>();
                    if (!At("]"))
                        do
                        {
                            var fieldStart = Current;
                            if (Match("...")) { fields.Add(new("atom", fieldStart, position, [])); break; }
                            _ = Match("optional");
                            var name = FieldName();
                            var fieldType = Match("=") ? Type() : null;
                            fields.Add(new("typeField", fieldStart, position, fieldType is null ? [name] : [name, fieldType]));
                        } while (Match(","));
                    Take("]");
                    var record = new Node("record", recordStart, position, fields);
                    return start == recordStart ? record : new("tableType", start, position, [record]);
                }
                if (Match("{")) return Sequence("list", start, "}", true);
                if (At("function") && Next(Current + 1) < tokens.Count && tokens[Next(Current + 1)].Text == "(")
                {
                    Advance();
                    var parameterStart = Take("(");
                    var parameters = new List<Node>();
                    if (!At(")"))
                        do
                        {
                            var itemStart = Current;
                            _ = Match("optional");
                            Identifier();
                            Take("as");
                            var parameterType = Type();
                            parameters.Add(new("parameter", itemStart, position, [parameterType]));
                        } while (Match(","));
                    Take(")");
                    var arguments = new Node("parameters", parameterStart, position, parameters);
                    Take("as");
                    var result = Type();
                    return new("functionType", start, position, [arguments, result]);
                }
                if (Done || tokens[Current].Kind != TokenKind.Word || Reserved.Contains(Text) && Text is not ("type" or "null")) throw Invalid();
                Advance();
                return new("typeAtom", start, position, []);
            }
            finally { depth--; }
        }

        /// <summary>判断原始词元能否用作声明或 section 引用名称, 排除未加引号的关键字和内置常量.</summary>
        private static bool IsIdentifier(Token value) => value.Kind == TokenKind.QuotedName
            || value.Kind == TokenKind.Word && !Reserved.Contains(value.Text) && !Intrinsics.Contains(value.Text);

        /// <summary>读取一个普通或 quoted 标识符; 缺失或遇到保留名称时报语法错误.</summary>
        private void Identifier()
        {
            if (Done || !IsIdentifier(tokens[Current])) throw Invalid();
            Advance();
        }

        /// <summary>为每次递归显式计数, 顶层表达式本身不计入 128 层嵌套.</summary>
        private void Enter()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++depth > MaximumDepth + 1) throw Limit();
        }

        /// <summary>显式列出支持的二元运算符, 不猜测未知语法.</summary>
        private static int Precedence(string value) => value switch
        {
            "meta" => 0,
            "??" => 1,
            "or" => 2,
            "and" => 3,
            "as" or "is" => 4,
            "=" or "<>" => 5,
            "<" or ">" or "<=" or ">=" => 6,
            "+" or "-" or "&" => 7,
            "*" or "/" => 8,
            _ => -1
        };

        /// <summary>注释不参与语法, 其源顺序由最终词元写入器保留.</summary>
        private int Next(int index)
        {
            while (index < tokens.Count && IsComment(tokens[index])) { cancellationToken.ThrowIfCancellationRequested(); index++; }
            return index;
        }
        private int Current => Next(position);
        private string Text => Current < tokens.Count ? tokens[Current].Text : "";
        private bool Done => Current >= tokens.Count;
        /// <summary>精确匹配大小写敏感的 M 关键字或符号.</summary>
        private bool At(string value) => Text == value;
        /// <summary>消费一个已确认的有效词元.</summary>
        private void Advance() { cancellationToken.ThrowIfCancellationRequested(); position = Current + 1; }
        /// <summary>可选消费关键字或分隔符.</summary>
        private bool Match(string value) { if (!At(value)) return false; Advance(); return true; }
        /// <summary>必须消费指定结构符, 残缺输入不补齐.</summary>
        private int Take(string value) { var index = Current; if (!Match(value)) throw Invalid(); return index; }
    }

    /// <summary>块注释和行注释均保留为独立原始词元.</summary>
    private static bool IsComment(Token value) => value.Kind is TokenKind.BlockComment or TokenKind.LineComment;
}
