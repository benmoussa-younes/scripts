// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;

namespace Scripts.Runtime;

internal static class ArgumentAccess
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Text(Value[] arguments, int position) => ((StringValue)arguments[position]).Text;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string PathTextOf(Value[] arguments, int position) => ((PathValue)arguments[position]).Text;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Integer(Value[] arguments, int position) => ((IntegerValue)arguments[position]).Number;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Float(Value[] arguments, int position) => ((FloatValue)arguments[position]).Number;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ListValue List(Value[] arguments, int position) => (ListValue)arguments[position];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MapValue Map(Value[] arguments, int position) => (MapValue)arguments[position];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ResultValue Result(Value[] arguments, int position) => (ResultValue)arguments[position];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static OptionValue Option(Value[] arguments, int position) => (OptionValue)arguments[position];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FunctionValue Function(Value[] arguments, int position) => (FunctionValue)arguments[position];
}
