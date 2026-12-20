// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Stdlib;

internal static class StandardModuleFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["io.read_standard_input"] = ReadStandardInput;
        table["io.read_standard_input_line"] = ReadLine;
        table["io.read_standard_input_secret"] = ReadStandardInputSecret;
        table["io.write_standard_output"] = Write;
        table["process.defer"] = Defer;
    }

    private static Value ReadStandardInputSecret(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var maximumBytes = SystemValues.IntegerAt(arguments, 0);
            if (maximumBytes < 1 || maximumBytes > SystemLimits.MaximumUnits)
            {
                throw new IoFailureException(
                    IoErrorKinds.InvalidArgument,
                    string.Empty,
                    $"maximum_bytes must be between 1 and {SystemLimits.MaximumUnits}");
            }

            context.StandardOutput.Flush();
            return SystemValues.Success(new SecretValue(
                "raw_key",
                context.StandardInput.ReadToEndBytes((int)maximumBytes)));
        });

    private static Value ReadStandardInput(RuntimeContext context, Value[] arguments)
    {

        context.StandardOutput.Flush();
        return SystemValues.GuardIo(() => SystemValues.Success(new StringValue(context.StandardInput.ReadToEnd())));
    }

    private static Value ReadLine(RuntimeContext context, Value[] arguments)
    {
        context.StandardOutput.Flush();
        return SystemValues.GuardIo(() => SystemValues.Success(new StringValue(context.StandardInput.ReadLine())));
    }

    private static Value Write(RuntimeContext context, Value[] arguments)
    {
        context.StandardOutput.Write(SystemValues.TextAt(arguments, 0));
        return UnitValue.Instance;
    }

    private static Value Defer(RuntimeContext context, Value[] arguments)
    {
        context.RegisterDeferredAction((FunctionValue)arguments[0]);
        return UnitValue.Instance;
    }
}
