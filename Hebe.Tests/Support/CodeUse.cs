using System.Reflection;
using System.Reflection.Emit;

namespace Hebe.Tests.Support;

/// <summary>What the compiled code of each of Hebe's classes uses: types, members and texts. Read from its IL, so a call inside a method counts too.</summary>
internal static class CodeUse
{
    public sealed record Use(Type By, string Where, MemberInfo What);
    public sealed record Text(Type By, string Where, string Value);

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    public static readonly Assembly Hebe = typeof(Plugin).Assembly;
    public static readonly IReadOnlyList<Use> Uses;
    public static readonly IReadOnlyList<Text> Texts;

    static CodeUse()
    {
        List<Use> uses = [];
        List<Text> texts = [];
        foreach (var type in Hebe.GetTypes())
        {
            void Saw(string where, MemberInfo? what) { if (what != null) uses.Add(new Use(type, where, what)); }
            void Saying(string where, string? text) { if (text != null) texts.Add(new Text(type, where, text)); }
            Saw("base", type.BaseType);
            foreach (var i in type.GetInterfaces()) Saw("interface", i);
            foreach (var f in type.GetFields(All))
            {
                Saw(f.Name, f.FieldType);
                if (f is { IsLiteral: true, FieldType.IsEnum: false }) Saying(f.Name, f.GetRawConstantValue() as string);
            }
            foreach (var m in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                foreach (var p in m.GetParameters()) Saw(m.Name, p.ParameterType);
                if (m is MethodInfo { ReturnType: var returned }) Saw(m.Name, returned);
                foreach (var a in m.GetCustomAttributesData().Where(a => a.AttributeType.Name == "GeneratedRegexAttribute")) Saying(m.Name, a.ConstructorArguments[0].Value as string);
                if (m.GetMethodBody() is not { } body) continue;
                foreach (var local in body.LocalVariables) Saw(m.Name, local.LocalType);
                foreach (var (code, token) in Tokens(body.GetILAsByteArray()!))
                    if (code.OperandType == OperandType.InlineString) Saying(m.Name, type.Module.ResolveString(token));
                    else Saw(m.Name, type.Module.ResolveMember(token, type.IsGenericType ? type.GetGenericArguments() : null, m.IsGenericMethodDefinition ? m.GetGenericArguments() : null));
            }
        }
        (Uses, Texts) = (uses, texts);
    }

    private static IEnumerable<(OpCode Code, int Token)> Tokens(byte[] il)
    {
        for (int at = 0; at < il.Length;)
        {
            short value = il[at++];
            if (value == 0xFE) value = (short)(0xFE00 | il[at++]);
            var code = Codes[value];
            switch (code.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar: at += 1; break;
                case OperandType.InlineVar: at += 2; break;
                case OperandType.InlineI8 or OperandType.InlineR: at += 8; break;
                case OperandType.InlineSwitch: at += 4 + 4 * BitConverter.ToInt32(il, at); break;
                case OperandType.InlineString or OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok:
                    yield return (code, BitConverter.ToInt32(il, at));
                    at += 4;
                    break;
                default: at += 4; break;
            }
        }
    }

    /// <summary>The types a member drags in: its own, its declaring type, and what they are made of.</summary>
    public static IEnumerable<Type> TypesOf(MemberInfo what)
    {
        var todo = new Stack<Type?>([what as Type ?? what.DeclaringType]);
        if (what is MethodInfo { IsGenericMethod: true } m) foreach (var a in m.GetGenericArguments()) todo.Push(a);
        while (todo.TryPop(out var t))
        {
            if (t == null || t.IsGenericParameter) continue;
            if (t.HasElementType) { todo.Push(t.GetElementType()); continue; }
            yield return t;
            if (t.IsGenericType) foreach (var a in t.GetGenericArguments()) todo.Push(a);
        }
    }

    /// <summary>The class in the source file, for what the compiler made out of it.</summary>
    public static Type Outer(Type t) { while (t.DeclaringType is { } d) t = d; return t; }
}
