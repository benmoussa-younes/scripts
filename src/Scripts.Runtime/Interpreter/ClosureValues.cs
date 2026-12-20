// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Interpreter;

internal sealed class UserFunctionValue(string name, IReadOnlyList<Parameter> parameters, BlockStatement body, Scope closureScope, FunctionDeclaration declaration) : FunctionValue
{
    public string Name { get; } = name;

    public FunctionDeclaration Declaration { get; } = declaration;

    public IReadOnlyList<Parameter> Parameters { get; } = parameters;

    public BlockStatement Body { get; } = body;

    public Scope ClosureScope { get; } = closureScope;

    public bool ClosureFree { get; } = !ClosureAnalysis.ContainsClosure(body);

    public override bool IsPure { get; } = !ProgramExecution.MayHaveSideEffects(body);

    public override int Arity => Parameters.Count;
}

internal sealed class LambdaValue(IReadOnlyList<LambdaParameter> parameters, Expression body, Scope closureScope) : FunctionValue
{
    public IReadOnlyList<LambdaParameter> Parameters { get; } = parameters;

    public Expression Body { get; } = body;

    public Scope ClosureScope { get; } = closureScope;

    public bool ClosureFree { get; } = !ClosureAnalysis.ContainsClosure(body);

    public override bool IsPure { get; } = !ProgramExecution.MayHaveSideEffects(body);

    public override int Arity => Parameters.Count;
}
