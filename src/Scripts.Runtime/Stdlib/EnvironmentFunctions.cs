// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Platform;
using Scripts.Runtime.Processes;
using static Scripts.Runtime.ArgumentAccess;

namespace Scripts.Runtime;

internal static class EnvironmentFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["environment.get_variable"] = Get;
        table["environment.get_secret"] = GetSecret;
        table["environment.set_variable"] = Set;
        table["environment.remove_variable"] = Remove;
        table["environment.all_variables"] = All;
    }

    private static Value Get(RuntimeContext context, Value[] arguments)
    {
        var name = Text(arguments, 0);
        if (IsInvalidName(name))
        {
            return InvalidNameFailure(name);
        }

        if (context.Policy is { } policy && !policy.AllowsEnvironment(name))
        {
            context.PolicyAudit?.Record("environment", "deny", name);
            return ResultValue.Error(ErrorValues.EnvironmentFailure("permission_denied", name, "the capability policy does not allow this environment variable"));
        }

        var value = Environment.GetEnvironmentVariable(name);
        if (value is null && ChildEnvironment.TryFindInvalidName(name, out var rawValue))
        {

            return ResultValue.Ok(new StringValue(NativeText.DecodeLenient(rawValue!)));
        }

        return value is null
            ? ResultValue.Error(ErrorValues.EnvironmentFailure("not_found", name, "missing environment variable"))
            : ResultValue.Ok(new StringValue(value));
    }

    private static Value GetSecret(RuntimeContext context, Value[] arguments)
    {
        var name = Text(arguments, 0);
        if (IsInvalidName(name))
        {
            return InvalidNameFailure(name);
        }

        if (context.Policy is { } policy && !policy.AllowsEnvironment(name))
        {
            context.PolicyAudit?.Record("environment", "deny", name);
            return ResultValue.Error(ErrorValues.EnvironmentFailure("permission_denied", name, "the capability policy does not allow this environment variable"));
        }

        var value = Environment.GetEnvironmentVariable(name);
        if (value is null && ChildEnvironment.TryFindInvalidName(name, out var rawValue))
        {
            return ResultValue.Ok(new SecretValue("raw_key", System.Text.Encoding.UTF8.GetBytes(NativeText.DecodeLenient(rawValue!))));
        }

        return value is null
            ? ResultValue.Error(ErrorValues.EnvironmentFailure("not_found", name, "missing environment variable"))
            : ResultValue.Ok(new SecretValue("raw_key", System.Text.Encoding.UTF8.GetBytes(value)));
    }

    private static Value Set(RuntimeContext context, Value[] arguments)
    {
        var name = Text(arguments, 0);
        var value = Text(arguments, 1);
        if (IsInvalidName(name))
        {
            return InvalidNameFailure(name);
        }

        if (context.Policy is { } policy && !policy.AllowsEnvironment(name))
        {
            context.PolicyAudit?.Record("environment", "deny", name);
            return ResultValue.Error(ErrorValues.EnvironmentFailure("permission_denied", name, "the capability policy does not allow this environment variable"));
        }

        if (value.Contains('\0'))
        {
            return ResultValue.Error(ErrorValues.EnvironmentFailure("invalid_argument", name, "the value contains the NUL character, which is forbidden"));
        }

        if (ChildEnvironment.TryFindInvalidName(name, out _))
        {

            return InvalidNameFailure(name);
        }

        Environment.SetEnvironmentVariable(name, value);
        return ResultValue.Ok(UnitValue.Instance);
    }

    private static Value Remove(RuntimeContext context, Value[] arguments)
    {
        var name = Text(arguments, 0);
        if (IsInvalidName(name))
        {
            return InvalidNameFailure(name);
        }

        if (context.Policy is { } policy && !policy.AllowsEnvironment(name))
        {
            context.PolicyAudit?.Record("environment", "deny", name);
            return ResultValue.Error(ErrorValues.EnvironmentFailure("permission_denied", name, "the capability policy does not allow this environment variable"));
        }

        if (ChildEnvironment.TryFindInvalidName(name, out _))
        {
            return InvalidNameFailure(name);
        }

        Environment.SetEnvironmentVariable(name, null);
        return ResultValue.Ok(UnitValue.Instance);
    }

    private static Value All(RuntimeContext context, Value[] arguments)
    {
        var variables = new List<KeyValuePair<string, string>>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var name = (string)entry.Key;
            if (context.Policy is { } policy && !policy.AllowsEnvironment(name))
            {
                continue;
            }

            variables.Add(new(name, (string?)entry.Value ?? string.Empty));
        }

        variables.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));
        var map = new MapValue();
        foreach (var variable in variables)
        {
            map.Set(new StringValue(variable.Key), new StringValue(variable.Value));
        }

        return map;
    }

    private static bool IsInvalidName(string name) => name.Length == 0 || name.Contains('=') || name.Contains('\0');

    private static ResultValue InvalidNameFailure(string name) =>
        ResultValue.Error(ErrorValues.EnvironmentFailure("invalid_argument", name, "invalid variable name (empty, or containing `=` or NUL)"));
}
