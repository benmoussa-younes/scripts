// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;
using Scripts.Runtime.Parallel;

namespace Scripts.Runtime.Interpreter;

public static class ProgramInterpreter
{
    public static ExecutionOutcome Run(LoadedProgram program, RuntimeContext context)
    {


        ParallelPool.BeginRun();
        try
        {
            var execution = new ProgramExecution(program, context);
            context.FunctionInvokerOne = execution.InvokeOneFromStandardLibrary;
            context.FunctionInvokerOneOwned = execution.InvokeOneOwnedFromStandardLibrary;
            context.FunctionInvokerTwo = execution.InvokeTwoFromStandardLibrary;
            return execution.Execute();
        }
        finally
        {



            ParallelPool.Quiesce();
        }
    }
}
