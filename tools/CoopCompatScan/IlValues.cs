using System.Diagnostics.CodeAnalysis;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan;

/// <summary>A value the IL tracker knows, or <see cref="Unknown"/>.</summary>
internal abstract record IlValue
{
    internal static readonly IlValue Unknown = new UnknownValue();
    internal static readonly IlValue Null = new NullValue();
}

internal sealed record UnknownValue : IlValue;

internal sealed record NullValue : IlValue;

/// <summary>A type from typeof(X), with its Cecil reference so members can be looked up on it.</summary>
internal sealed record TypeValue(string FullName, TypeReference Reference) : IlValue;

/// <summary>An int or bool constant.</summary>
internal sealed record IntValue(int Number) : IlValue;

/// <summary>A string constant.</summary>
internal sealed record StringValue(string Text) : IlValue;

/// <summary>A method found by a constant lookup, as DeclaringType::Name.</summary>
internal sealed record MethodValue(string Key) : IlValue;

/// <summary>A HarmonyMethod wrapping a known method, or an unknown one (Key null).</summary>
internal sealed record HarmonyMethodValue(string? Key) : IlValue;

/// <summary>
/// Follows constants through one method's IL (typeof, strings, AccessTools lookups, HarmonyMethod) to tie a Harmony.Patch
/// call or TargetMethod return to the method it names. Fields, parameters and untrusted locals are Unknown, never guessed.
/// </summary>
internal static class IlValues
{
    /// <summary>A call with the values of its arguments (the instance first for instance calls).</summary>
    internal readonly record struct Call(Instruction Instruction, MethodReference Method, IReadOnlyList<IlValue> Arguments);

    /// <summary>Every call the method makes, with the values of its arguments.</summary>
    internal static void ForEachCall(MethodDefinition method, Action<Call> onCall) => Walk(method, onCall, _ => { });

    /// <summary>Every value the method returns (one per ret instruction).</summary>
    internal static List<IlValue> ReturnedValues(MethodDefinition method)
    {
        var values = new List<IlValue>();
        Walk(method, _ => { }, values.Add);
        return values;
    }

    /// <summary>Runs through the method once, reporting every call and every returned value.</summary>
    private static void Walk(MethodDefinition method, Action<Call> onCall, Action<IlValue> onReturn)
    {
        if (!method.HasBody) return;
        var body = method.Body;
        var branchTargets = body.Instructions.SelectMany(BranchTargets)
            .Concat(body.ExceptionHandlers.SelectMany(h => new[] { h.HandlerStart, h.FilterStart }).Where(i => i != null))
            .ToHashSet();
        var trusted = TrustedLocals(body, branchTargets);
        var locals = new Dictionary<int, IlValue>();
        var stack = new List<IlValue>();

        foreach (var instruction in body.Instructions)
        {
            if (branchTargets.Contains(instruction))
                for (var i = 0; i < stack.Count; i++) stack[i] = IlValue.Unknown;

            if (TryPushConstant(instruction, stack)) continue;
            if (TryTrackLocal(instruction, stack, locals, trusted)) continue;
            if (instruction.OpCode == OpCodes.Ret)
            {
                if (method.ReturnType.FullName != "System.Void") onReturn(Pop(stack));
                stack.Clear();
                continue;
            }
            if (TryReadCall(instruction, stack, onCall)) continue;

            for (var i = PopCount(instruction, stack.Count); i > 0; i--) Pop(stack);
            for (var i = PushCount(instruction.OpCode); i > 0; i--) stack.Add(IlValue.Unknown);
        }
    }

    /// <summary>A constant (typeof, string, null, int) or a dup; true when the instruction was one of those.</summary>
    private static bool TryPushConstant(Instruction instruction, List<IlValue> stack)
    {
        var op = instruction.OpCode;
        if (op == OpCodes.Ldtoken)
        {
            stack.Add(instruction.Operand switch
            {
                TypeReference type => new TypeValue(type.GetElementType().FullName, type),
                MethodReference target => new MethodValue(Key(target.DeclaringType, target.Name)),
                _ => IlValue.Unknown,
            });
            return true;
        }
        if (op == OpCodes.Dup)
        {
            var top = Pop(stack);
            stack.Add(top);
            stack.Add(top);
            return true;
        }
        IlValue? constant = op.Code switch
        {
            Code.Ldstr => new StringValue((string)instruction.Operand),
            Code.Ldnull => IlValue.Null,
            _ => IntConstant(instruction) is { } number ? new IntValue(number) : null,
        };
        if (constant == null) return false;
        stack.Add(constant);
        return true;
    }

    /// <summary>A local store or load; a load gives the stored value only for a trusted local.</summary>
    private static bool TryTrackLocal(Instruction instruction, List<IlValue> stack, Dictionary<int, IlValue> locals, HashSet<int> trusted)
    {
        if (IsStoreLocal(instruction))
        {
            locals[LocalIndex(instruction)] = Pop(stack);
            return true;
        }
        if (!IsLoadLocal(instruction)) return false;
        var index = LocalIndex(instruction);
        var known = trusted.Contains(index) && locals.ContainsKey(index);
        stack.Add(known ? locals[index] : IlValue.Unknown);
        return true;
    }

    /// <summary>A call or constructor: pops its arguments, reports it, and pushes what the tracker knows of its result.</summary>
    private static bool TryReadCall(Instruction instruction, List<IlValue> stack, Action<Call> onCall)
    {
        var op = instruction.OpCode;
        var isNew = op == OpCodes.Newobj;
        var isCall = isNew || op == OpCodes.Call || op == OpCodes.Callvirt;
        if (!isCall || instruction.Operand is not MethodReference callee) return false;

        var hasInstance = callee.HasThis && !isNew;
        var count = callee.Parameters.Count + (hasInstance ? 1 : 0);
        var arguments = new IlValue[count];
        for (var i = count - 1; i >= 0; i--) arguments[i] = Pop(stack);
        onCall(new Call(instruction, callee, arguments));
        if (isNew || callee.ReturnType.FullName != "System.Void")
            stack.Add(Evaluate(callee, isNew, arguments));
        return true;
    }

    /// <summary>The method a value names, when it names one.</summary>
    internal static string? MethodKey(IlValue value) => value switch
    {
        MethodValue method => method.Key,
        HarmonyMethodValue harmony => harmony.Key,
        _ => null,
    };

    /// <summary>DeclaringType::Name with nested types written the Cecil way (Outer/Inner).</summary>
    internal static string Key(TypeReference type, string name) => GameApi.MemberKey(type.GetElementType().FullName, name);

    /// <summary>A type name written in source or reflection style, in Cecil's form.</summary>
    internal static string CecilTypeName(string name) => name.Replace('+', '/');

    private static IlValue Evaluate(MethodReference callee, bool isNew, IlValue[] arguments)
    {
        var type = callee.DeclaringType.GetElementType().FullName;
        var name = callee.Name;
        if (type == "System.Type" && name == "GetTypeFromHandle" && arguments.Length == 1) return arguments[0];
        if (type == "System.Reflection.MethodBase" && name == "GetMethodFromHandle" && arguments.Length >= 1) return arguments[0];

        if (GameApi.IsAccessTools(type)) return EvaluateAccessTools(name, arguments);

        // Type.GetMethod also finds public methods on base types, so the declaring type must be looked up.
        var isTypeLookup = type == "System.Type" && name == "GetMethod";
        if (isTypeLookup && TypeAndName(arguments, out var owner, out var method))
            return Found(MemberLookup.DeclaringType(owner, method, MemberKind.Method, LookupScope.WithBases), method);

        if (type == "HarmonyLib.HarmonyMethod")
        {
            if (isNew && TypeAndName(arguments, out var patchType, out var patchName))
                return new HarmonyMethodValue(GameApi.MemberKey(patchType.FullName, patchName));
            var wrapsMethod = isNew || name == "op_Implicit";
            if (wrapsMethod && arguments.Length >= 1) return new HarmonyMethodValue(MethodKey(arguments[0]));
            return new HarmonyMethodValue(null);
        }
        return IlValue.Unknown;
    }

    /// <summary>
    /// AccessTools lookups, with Harmony's own rules: Method, PropertyGetter and PropertySetter also search base types,
    /// the Declared forms don't, and Constructor's searchForStatic picks the static constructor.
    /// </summary>
    private static IlValue EvaluateAccessTools(string name, IlValue[] arguments)
    {
        if (name is "Constructor" or "DeclaredConstructor")
        {
            if (arguments.Length < 1 || arguments[0] is not TypeValue ctorType) return IlValue.Unknown;
            // (Type, Type[] parameters = null, bool searchForStatic = false). Only the no parameter types form is read,
            // because which constructor a parameter list picks depends on overloads the scan doesn't follow.
            var noParameterTypes = arguments.Length < 2 || arguments[1] is NullValue;
            var searchForStatic = arguments.Length >= 3 ? arguments[2] : new IntValue(0);
            if (!noParameterTypes || searchForStatic is not IntValue flag) return IlValue.Unknown;
            var isStatic = flag.Number != 0;
            var ctorScope = name == "DeclaredConstructor" ? LookupScope.DeclaredOnly : LookupScope.WithBases;
            var ctorOwner = MemberLookup.ConstructorOwner(ctorType, isStatic, ctorScope);
            return Found(ctorOwner, isStatic ? ".cctor" : ".ctor");
        }

        var kind = name switch
        {
            "Method" or "DeclaredMethod" => MemberKind.Method,
            "PropertyGetter" or "DeclaredPropertyGetter" => MemberKind.Getter,
            "PropertySetter" or "DeclaredPropertySetter" => MemberKind.Setter,
            _ => (MemberKind?)null,
        };
        if (kind is null) return IlValue.Unknown;
        var scope = name.StartsWith("Declared", StringComparison.Ordinal) ? LookupScope.DeclaredOnly : LookupScope.WithBases;
        var accessorPrefix = kind switch
        {
            MemberKind.Getter => "get_",
            MemberKind.Setter => "set_",
            _ => string.Empty,
        };

        if (TypeAndName(arguments, out var owner, out var member))
            return Found(MemberLookup.DeclaringType(owner, member, kind.Value, scope), accessorPrefix + member);

        // AccessTools.Method("Namespace.Type:Method") has no type reference to look the member up on, so only the
        // declared only form is trusted, and only with a full type name.
        if (scope == LookupScope.WithBases || arguments.Length < 1 || arguments[0] is not StringValue { Text: var joined })
            return IlValue.Unknown;
        var colon = joined.IndexOf(':');
        var hasFullType = colon > 0 && joined[..colon].Contains('.', StringComparison.Ordinal);
        return hasFullType
            ? new MethodValue(GameApi.MemberKey(CecilTypeName(joined[..colon]), accessorPrefix + joined[(colon + 1)..]))
            : IlValue.Unknown;
    }

    /// <summary>The (Type, string, ...) argument shape of a member lookup: a known type and a constant name first.</summary>
    private static bool TypeAndName(IlValue[] arguments, [NotNullWhen(true)] out TypeValue? type, out string name)
    {
        if (arguments.Length >= 2 && arguments[0] is TypeValue t && arguments[1] is StringValue { Text: var text })
        {
            (type, name) = (t, text);
            return true;
        }
        (type, name) = (null, string.Empty);
        return false;
    }

    /// <summary>A method value on the type that declares the member, or Unknown when that couldn't be settled.</summary>
    private static IlValue Found(string? declaringType, string methodName) =>
        declaringType is null ? IlValue.Unknown : new MethodValue(GameApi.MemberKey(declaringType, methodName));

    /// <summary>
    /// Locals whose one value can be trusted wherever they are read: stored exactly once, in the method's first block
    /// (before any branch, so the store runs before every read), and never passed by reference (ldloca), since a ref or
    /// out call could change them.
    /// </summary>
    private static HashSet<int> TrustedLocals(MethodBody body, HashSet<Instruction> branchTargets)
    {
        var addressTaken = body.Instructions
            .Where(i => i.OpCode.Code is Code.Ldloca or Code.Ldloca_S)
            .Select(i => ((VariableDefinition)i.Operand).Index)
            .ToHashSet();
        var storeCounts = body.Instructions.Where(IsStoreLocal).GroupBy(LocalIndex).ToDictionary(g => g.Key, g => g.Count());

        var entryStores = new HashSet<int>();
        foreach (var instruction in body.Instructions)
        {
            var startsNewBlock = instruction != body.Instructions[0] && branchTargets.Contains(instruction);
            if (startsNewBlock) break;
            if (IsStoreLocal(instruction)) entryStores.Add(LocalIndex(instruction));
            var endsBlock = instruction.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or
                FlowControl.Return or FlowControl.Throw;
            if (endsBlock) break;
        }

        return entryStores.Where(i => storeCounts.GetValueOrDefault(i) == 1 && !addressTaken.Contains(i)).ToHashSet();
    }

    /// <summary>The value of an ldc.i4 instruction, or null for any other instruction.</summary>
    private static int? IntConstant(Instruction instruction) => instruction.OpCode.Code switch
    {
        Code.Ldc_I4_M1 => -1,
        Code.Ldc_I4_0 => 0,
        Code.Ldc_I4_1 => 1,
        Code.Ldc_I4_2 => 2,
        Code.Ldc_I4_3 => 3,
        Code.Ldc_I4_4 => 4,
        Code.Ldc_I4_5 => 5,
        Code.Ldc_I4_6 => 6,
        Code.Ldc_I4_7 => 7,
        Code.Ldc_I4_8 => 8,
        Code.Ldc_I4_S => (sbyte)instruction.Operand,
        Code.Ldc_I4 => (int)instruction.Operand,
        _ => null,
    };

    private static IlValue Pop(List<IlValue> stack)
    {
        if (stack.Count == 0) return IlValue.Unknown;
        var value = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return value;
    }

    private static IEnumerable<Instruction> BranchTargets(Instruction instruction) => instruction.Operand switch
    {
        Instruction target => new[] { target },
        Instruction[] targets => targets,
        _ => Array.Empty<Instruction>(),
    };

    private static bool IsStoreLocal(Instruction i) =>
        i.OpCode.Code is Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3;

    private static bool IsLoadLocal(Instruction i) =>
        i.OpCode.Code is Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3;

    private static int LocalIndex(Instruction i) => i.OpCode.Code switch
    {
        Code.Stloc_0 or Code.Ldloc_0 => 0,
        Code.Stloc_1 or Code.Ldloc_1 => 1,
        Code.Stloc_2 or Code.Ldloc_2 => 2,
        Code.Stloc_3 or Code.Ldloc_3 => 3,
        _ => i.Operand is VariableDefinition variable
            ? variable.Index
            : throw new ArgumentException($"{i.OpCode} is not a local load or store", nameof(i)),
    };

    private static int PopCount(Instruction instruction, int depth) => instruction.OpCode.StackBehaviourPop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or
            StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or
            StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
            StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
        // PopAll (leave), and Varpop outside calls (calli) where the callee's shape is unknown: drop what is there.
        _ => depth,
    };

    private static int PushCount(OpCode op) => op.StackBehaviourPush switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1_push1 => 2,
        _ => 1,
    };
}
