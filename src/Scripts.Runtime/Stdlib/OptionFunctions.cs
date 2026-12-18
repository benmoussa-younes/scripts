// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;
using static Scripts.Runtime.ArgumentAccess;

namespace Scripts.Runtime;

/// <summary>The 3 option methods: presence tests and the default extractor.</summary>
internal static class OptionFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["option<T>.is_some"] = (context, arguments) => BooleanValue.From(Option(arguments, 0).IsSome);
        table["option<T>.is_none"] = (context, arguments) => BooleanValue.From(!Option(arguments, 0).IsSome);
        table["option<T>.value_or"] = UnwrapOr;
    }

    private static Value UnwrapOr(RuntimeContext context, Value[] arguments)
    {
        var option = Option(arguments, 0);
        return option.IsSome ? option.Payload.DeepCopy() : arguments[1];
    }
}
