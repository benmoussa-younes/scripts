// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using Scripts.Core;
using Scripts.Core.Json;
using CoreCallArgument = Scripts.Core.CallArgument;

namespace Scripts.Checker;

public static class ProgramExplainer
{
    public static string Explain(LoadedProgram program, IReadOnlyList<Diagnostic> warnings)
    {
        var builder = new StringBuilder();
        builder.Append("Script `").Append(program.Entry.Source.Path).Append("`:\n");
        foreach (var step in Steps(program))
        {
            builder.Append(' ', step.Depth * 2).Append(step.Text).Append('\n');
        }

        if (warnings.Count > 0)
        {
            builder.Append('\n').Append("Warnings:\n");
            foreach (var warning in warnings)
            {
                builder.Append("  [").Append(warning.Code).Append("] ").Append(warning.Message).Append('\n');
            }
        }

        return builder.ToString();
    }

    public static string ExplainJson(LoadedProgram program, IReadOnlyList<Diagnostic> warnings)
    {
        var writer = new JsonWriter();
        writer.BeginObject();
        writer.WriteProperty("schema_version", LanguageReference.SchemaVersion);
        writer.WriteProperty("exit_code", 0);
        writer.WriteProperty("success", true);
        writer.WriteProperty("command", "explain");
        writer.WriteProperty("script", program.Entry.Source.Path);
        writer.WriteName("steps");
        writer.BeginArray();
        foreach (var step in Steps(program))
        {
            writer.BeginObject();
            writer.WriteProperty("depth", step.Depth);
            writer.WriteProperty("kind", step.Kind);
            writer.WriteProperty("text", step.Text);
            writer.WriteProperty("destructive", step.Destructive);
            writer.WriteProperty("dangerous", step.Dangerous);
            writer.WriteProperty("line", step.Line);
            writer.WriteProperty("column", step.Column);
            writer.EndObject();
        }

        writer.EndArray();
        writer.WriteName("errors");
        writer.BeginArray();
        writer.EndArray();
        writer.WriteName("warnings");
        writer.BeginArray();
        foreach (var warning in warnings)
        {
            Scripts.Core.Reporting.DiagnosticReporter.WriteDiagnosticJson(writer, warning);
        }

        writer.EndArray();
        writer.EndObject();
        return writer.ToString();
    }

    public static string ExplainErrorJson(string script, IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, int exitCode)
    {
        var writer = new JsonWriter();
        writer.BeginObject();
        writer.WriteProperty("schema_version", LanguageReference.SchemaVersion);
        writer.WriteProperty("exit_code", exitCode);
        writer.WriteProperty("success", false);
        writer.WriteProperty("command", "explain");
        writer.WriteProperty("script", script);
        writer.WriteName("steps");
        writer.BeginArray();
        writer.EndArray();
        writer.WriteName("errors");
        writer.BeginArray();
        foreach (var error in errors)
        {
            Scripts.Core.Reporting.DiagnosticReporter.WriteDiagnosticJson(writer, error);
        }

        writer.EndArray();
        writer.WriteName("warnings");
        writer.BeginArray();
        foreach (var warning in warnings)
        {
            Scripts.Core.Reporting.DiagnosticReporter.WriteDiagnosticJson(writer, warning);
        }

        writer.EndArray();
        writer.EndObject();
        return writer.ToString();
    }

    public readonly record struct ExplanationStep(
        int Depth,
        string Kind,
        string Text,
        bool Destructive,
        bool Dangerous,
        int Line = 0,
        int Column = 0);

    public static IReadOnlyList<ExplanationStep> Steps(LoadedProgram program)
    {
        var steps = new List<ExplanationStep>();
        var explainer = new Explainer(steps, program.Entry.Source);
        foreach (var statement in program.Entry.Program.Statements)
        {
            explainer.Statement(statement, depth: 1);
        }

        return steps;
    }

    private sealed class Explainer(List<ExplanationStep> steps, SourceFile source)
    {
        private bool pendingDestructive;
        private bool pendingDangerous;

        public void Statement(Statement statement, int depth)
        {
            switch (statement)
            {
                case LetStatement let:
                    Emit(depth, "let",
                        "declares "
                        + (let.IsMutable ? "the mutable variable " : "the constant ")
                        + "`" + let.Name + "` = " + DescribeValue(let.Initializer),
                        let.Span);
                    break;
                case AssignmentStatement assignment:
                    Emit(depth, "assignment", DescribeAssignment(assignment), assignment.Span);
                    break;
                case ExpressionStatement expression:
                    ExplainExpressionStatement(expression.Expression, depth, expression.Span);
                    break;
                case IfStatement conditional:
                    ExplainIf(conditional, depth);
                    break;
                case WhileStatement loop:
                    Emit(depth, "while", "repeats while " + DescribeValue(loop.Condition) + ":", loop.Span);
                    Block(loop.Body, depth + 1);
                    break;
                case ForStatement forEach:
                    Emit(depth, "for", "for each `" + forEach.VariableName + "` of " + DescribeValue(forEach.Iterable) + ":", forEach.Span);
                    Block(forEach.Body, depth + 1);
                    break;
                case ReturnStatement ret:
                    Emit(depth, "return", ret.Value is null ? "returns" : "returns " + DescribeValue(ret.Value), ret.Span);
                    break;
                case BreakStatement:
                    Emit(depth, "break", "breaks the loop", statement.Span);
                    break;
                case ContinueStatement:
                    Emit(depth, "continue", "continues to the next iteration", statement.Span);
                    break;
                case FunctionDeclaration function:
                    ExplainFunction(function, depth);
                    break;
                case DestructuringLetStatement destructuring:
                    Emit(depth, "let", "destructures " + DescribeValue(destructuring.Initializer), destructuring.Span);
                    break;
                case RecordDeclaration record:
                    Emit(depth, "record", "declares the record `" + record.Name + "` with " + record.Fields.Count + " field(s)", record.Span);
                    break;
                case EnumDeclaration item:
                    Emit(depth, "enum", "declares the enum `" + item.Name + "` with " + item.Members.Count + " tag(s)", item.Span);
                    break;
                default:
                    Emit(depth, "expression", "statement", statement.Span);
                    break;
            }
        }

        private string DescribeAssignment(AssignmentStatement assignment)
        {
            var target = "`" + assignment.TargetName + "`";
            var value = DescribeValue(assignment.Value);
            return assignment.Operator switch
            {
                AssignOperator.AddAssign => "adds " + value + " to " + target,
                AssignOperator.SubtractAssign => "subtracts " + value + " from " + target,
                AssignOperator.MultiplyAssign => "multiplies " + target + " by " + value,
                AssignOperator.DivideAssign => "divides " + target + " by " + value,
                AssignOperator.ModuloAssign => "sets " + target + " to " + target + " modulo " + value,
                _ => "modifies " + target + " with " + value,
            };
        }

        private static string StatementKind(Expression expression) =>
            expression is MatchExpression ? "match" : "expression";

        private Span ElseKeywordSpan(Span anchor)
        {
            var index = source.Text.LastIndexOf("else", anchor.Start, StringComparison.Ordinal);
            return index >= 0 ? new Span(index, index + 4) : anchor;
        }

        private void ExplainIf(IfStatement conditional, int depth)
        {
            for (var index = 0; index < conditional.Branches.Count; index++)
            {
                var branch = conditional.Branches[index];
                Emit(depth, "if", (index == 0 ? "if " : "else if ") + DescribeValue(branch.Condition) + ":",
                    index == 0 ? branch.Span : ElseKeywordSpan(branch.Span));
                Block(branch.Body, depth + 1);
            }

            if (conditional.ElseBlock is not null)
            {
                Emit(depth, "if", "else:", ElseKeywordSpan(conditional.ElseBlock.Span));
                Block(conditional.ElseBlock, depth + 1);
            }
        }

        private void ExplainFunction(FunctionDeclaration function, int depth)
        {
            var parameters = string.Join(", ", function.Parameters.Select(parameter => $"`{parameter.Name}`"));
            Emit(
                depth,
                "function",
                "declares the function `" + function.Name + "` (" + parameters
                + (function.ReturnType is null ? ", no return value" : ", returns a value") + "):",
                function.Span);
            Block(function.Body, depth + 1);
        }

        private void Emit(int depth, string kind, string text, Span span)
        {
            var destructive = pendingDestructive;
            var dangerous = pendingDangerous;
            pendingDestructive = false;
            pendingDangerous = false;
            var (line, column) = source.GetPosition(span.Start);
            steps.Add(new ExplanationStep(depth, kind, text, destructive, dangerous, line, column));
        }

        private void Block(BlockStatement block, int depth)
        {
            foreach (var statement in block.Statements)
            {
                Statement(statement, depth);
            }
        }

        private void ExplainExpressionStatement(Expression expression, int depth, Span span)
        {
            if (expression is MatchExpression match)
            {
                Emit(depth, "match", "evaluates a `match` on " + DescribeValue(match.Scrutinee), span);
                ExplainMatchArms(match, depth + 1);
                return;
            }

            Emit(depth, StatementKind(expression), DescribeStatementExpression(expression), span);
        }

        private void ExplainMatchArms(MatchExpression match, int depth)
        {
            foreach (var arm in match.Arms)
            {
                Emit(depth, "arm", "arm " + DescribePattern(arm.Pattern) + ":", arm.Span);
                if (arm.BodyBlock is not null)
                {
                    Block(arm.BodyBlock, depth + 1);
                }
                else if (arm.BodyExpression is not null)
                {
                    ExplainExpressionStatement(arm.BodyExpression, depth + 1, arm.BodyExpression.Span);
                }
            }
        }

        private string DescribePattern(Pattern pattern) => pattern switch
        {
            WildcardPattern => "`_`",
            BindingPattern binding => "`" + binding.Name + "`",
            LiteralPattern literal => Describe(literal.Literal),
            AlternativePattern alternative => string.Join(" | ", alternative.Alternatives.Select(DescribePattern)),
            ResultPattern result => (result.IsOk ? "ok(" : "error(") + DescribePattern(result.Inner) + ")",
            SomePattern some => "some(" + DescribePattern(some.Inner) + ")",
            NonePattern => "none",
            EnumPattern item => "`" + item.TypeName + "." + item.MemberName + "`",
            RecordPattern record => "`" + record.TypeName + "` { " + string.Join(", ", record.Fields.Select(field => field.Name)) + " }",
            _ => "a pattern",
        };

        private string DescribeStatementExpression(Expression expression) => expression switch
        {
            CallExpression call => DescribeCall(call),
            PropagateExpression propagate => DescribeStatementExpression(propagate.Operand) + " (propagation of `?`)",
            OrExitExpression orExit => DescribeStatementExpression(orExit.Operand) + " (or exit with " + DescribeValue(orExit.Code) + ")",
            _ => Describe(expression),
        };

        private string DescribeCall(CallExpression call) => DescribeCall(call, prefixRisks: true);

        private string DescribeCall(CallExpression call, bool prefixRisks)
        {
            var target = call.Target;
            var describedArguments = call.Arguments.Select(argument => DescribeValue(argument.Expression)).ToList();
            var labelledArguments = call.Arguments
                .Select(argument => argument.Name is { } name
                    ? $"{name} = {DescribeValue(argument.Expression)}"
                    : DescribeValue(argument.Expression))
                .ToList();
            var receiver = call.Callee is MemberAccessExpression member ? DescribeValue(member.Target) : null;
            return target?.Kind switch
            {
                CallTargetKind.UserFunction => $"calls the function `{target.Declaration!.Name}` ({string.Join(", ", labelledArguments)})",
                CallTargetKind.ModuleFunction => $"calls `{target.ModuleAlias}.{target.Declaration!.Name}` ({string.Join(", ", labelledArguments)})",
                CallTargetKind.StdlibFunction or CallTargetKind.StdlibMethod when target.Stdlib is { } entry => DescribeStdlib(entry, call.Arguments, receiver, prefixRisks),
                _ => $"calls `{Describe(call.Callee)}` ({string.Join(", ", describedArguments)})",
            };
        }

        private string DescribeStdlib(StdlibEntry entry, IReadOnlyList<CoreCallArgument> arguments, string? receiverDescription, bool prefixRisks)
        {
            var rendered = entry.ExplainTemplate;
            if (entry.Kind == StdlibKind.Method && receiverDescription is not null)
            {
                rendered = rendered.Replace("{receiver}", receiverDescription, StringComparison.Ordinal);
            }

            var positional = arguments.All(argument => argument.Name is null);
            for (var index = 0; index < entry.Parameters.Count; index++)
            {
                var parameter = entry.Parameters[index];
                var argument = arguments.FirstOrDefault(candidate => candidate.Name == parameter.Name)
                    ?? (positional && index < arguments.Count ? arguments[index] : null);
                var value = argument is not null ? DescribeValue(argument.Expression) : parameter.Name;
                rendered = rendered.Replace("{" + parameter.Name + "}", value, StringComparison.Ordinal);
            }

            if (entry.Destructive)
            {
                pendingDestructive = true;
            }

            if (entry.Dangerous)
            {
                pendingDangerous = true;
            }

            var prefix = !prefixRisks
                ? string.Empty
                : entry.Destructive
                    ? "destructive operation: "
                    : entry.Dangerous ? "dangerous operation: " : string.Empty;
            return prefix + rendered;
        }

        private string DescribeValue(Expression expression) => expression switch
        {
            CallExpression call => "the value that " + DescribeCall(call, prefixRisks: false),
            MatchExpression match => "a `match` on " + DescribeValue(match.Scrutinee),
            _ => Describe(expression),
        };

        private string Describe(Expression expression) => expression switch
        {
            IntegerLiteral integer => integer.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FloatLiteral number => number.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            BooleanLiteral boolean => boolean.Value ? "true" : "false",
            StringLiteral text => $"the string \"{Escape(text.Value)}\"",
            InterpolatedString text => $"the string \"{RenderInterpolated(text.Parts)}\"",
            PathLiteral path => $"the path \"{RenderInterpolated(path.Parts)}\"",
            IdentifierExpression identifier => $"`{identifier.Name}`",
            CallExpression call => DescribeValue(call),
            ListLiteral list => $"the list [{string.Join(", ", list.Elements.Select(Describe))}]",
            MapLiteral map => $"the table {{{string.Join(", ", map.Entries.Select(entry => Describe(entry.Key) + ": " + Describe(entry.Value)))}}}",
            UnaryExpression unary => unary.Operator == UnaryOperator.Not
                ? "not " + Describe(unary.Operand)
                : "-" + Describe(unary.Operand),
            BinaryExpression binary => Describe(binary.Left) + " " + OperatorSymbol(binary.Operator) + " " + Describe(binary.Right),
            IndexExpression index => Describe(index.Target) + "[" + Describe(index.Index) + "]",
            MemberAccessExpression member => Describe(member.Target) + "." + member.MemberName,
            PropagateExpression propagate => Describe(propagate.Operand) + " (propagation of `?`)",
            OrExitExpression orExit => Describe(orExit.Operand) + " (or exit with " + Describe(orExit.Code) + ")",
            OkExpression { Value: null } => "an empty `ok`",
            OkExpression ok => "a success containing " + Describe(ok.Value!),
            SomeExpression some => "a present option containing " + Describe(some.Value),
            NoneExpression => "an absent option",
            ErrorExpression error => "an error containing " + Describe(error.Value),
            ErrorConstructorExpression errorConstructor => "a constructed error (" + Describe(errorConstructor.Kind) + ")",
            MatchExpression match => "a `match` on " + DescribeValue(match.Scrutinee),
            LambdaExpression => "a lambda",
            BlockExpression => "a block",
            _ => "an expression",
        };

        private static string Escape(string value)
        {
            var text = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                text.Append(character switch
                {
                    '\\' => "\\\\",
                    '"' => "\\\"",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    _ when char.IsControl(character) => $"\\u{(int)character:x4}",
                    _ => character.ToString(),
                });
            }

            return text.ToString();
        }

        private static string OperatorSymbol(BinaryOperator op) => op switch
        {
            BinaryOperator.Add => "+",
            BinaryOperator.Subtract => "-",
            BinaryOperator.Multiply => "*",
            BinaryOperator.Divide => "/",
            BinaryOperator.Modulo => "%",
            BinaryOperator.Equal => "==",
            BinaryOperator.NotEqual => "!=",
            BinaryOperator.Less => "<",
            BinaryOperator.LessOrEqual => "<=",
            BinaryOperator.Greater => ">",
            BinaryOperator.GreaterOrEqual => ">=",
            BinaryOperator.And => "and",
            BinaryOperator.Or => "or",
            _ => "?",
        };

        private string RenderInterpolated(IReadOnlyList<StringPart> parts)
        {
            var text = new StringBuilder();
            foreach (var part in parts)
            {
                switch (part)
                {
                    case TextPart literal:
                        text.Append(Escape(literal.Text));
                        break;
                    case InterpolationPart interpolation:
                        text.Append('{').Append(Describe(interpolation.Expression)).Append('}');
                        break;
                }
            }

            return text.ToString();
        }
    }
}
