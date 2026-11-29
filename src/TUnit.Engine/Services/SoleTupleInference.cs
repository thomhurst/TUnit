using System.Diagnostics.CodeAnalysis;
using TUnit.Core.Helpers;
using TUnit.Engine.Helpers;

namespace TUnit.Engine.Services;

// Sole data tuples can reconstruct their elements at invocation. Optional/params tails
// and ordinary parameters use TestGenericTypeResolver's strict inference instead.
internal static class SoleTupleInference
{
    private enum InferenceMode
    {
        // Walk the row structurally; later occurrences replace earlier bindings.
        Structural,
        // An interface/base candidate must agree with existing bindings and be assignable.
        Candidate
    }

    [RequiresUnreferencedCode("Type mapping inference uses Type.GetInterfaces and reflection")]
    // On false, callers must discard bindings: runtime callers abort the row with a
    // resolution exception, and declared-row discovery discards its local dictionary.
    internal static bool TryInfer(Type parameterType, Type argumentType, Dictionary<Type, Type> bindings)
        => TryInfer(parameterType, argumentType, bindings, InferenceMode.Structural);

    // Bindings a base-class or interface candidate inferred come from its invariant type arguments, so they are exact:
    // a later bare tuple element must not widen them (#7883 review).
    // Every type parameter the candidate's parameter type mentions is exact, including bindings the candidate only
    // confirmed; bindings it inherited from other elements keep their kind.
    private static void CommitCandidateBindings(Dictionary<Type, Type> bindings, Dictionary<Type, Type> candidate, Type parameterType)
    {
        var exactKeys = ExactBindings.GetOrCreateValue(bindings);
        var mentioned = new HashSet<Type>();
        CollectGenericParameters(parameterType, mentioned);
        foreach (var binding in candidate)
        {
            if (mentioned.Contains(binding.Key))
            {
                exactKeys.Add(binding.Key);
            }

            bindings[binding.Key] = binding.Value;
        }
    }

    private static void CollectGenericParameters(Type type, HashSet<Type> result)
    {
        if (type.IsGenericParameter)
        {
            result.Add(type);
        }
        else if (type.HasElementType)
        {
            CollectGenericParameters(type.GetElementType()!, result);
        }
        else if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                CollectGenericParameters(argument, result);
            }
        }
    }

    [RequiresUnreferencedCode("Type mapping inference uses Type.GetInterfaces and reflection")]
    private static bool TryMergeCandidate(Type parameterType, Type candidateType, Dictionary<Type, Type> bindings)
    {
        var candidateBindings = new Dictionary<Type, Type>(bindings);
        if (!TryInfer(parameterType, candidateType, candidateBindings, InferenceMode.Candidate)) return false;
        CommitCandidateBindings(bindings, candidateBindings, parameterType);
        return true;
    }

    // Type parameters bound from an exact position (an array element or a non-tuple type argument) in a mapping; a
    // bare tuple element never widens them, as in the shared unifier and the generator (#7883 review).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<Type, Type>, HashSet<Type>> ExactBindings = new();

    [RequiresUnreferencedCode("Type mapping inference uses Type.GetInterfaces and reflection")]
    private static bool TryInfer(
        Type parameterType,
        Type argumentType,
        Dictionary<Type, Type> typeMapping, InferenceMode mode, bool exact = false)
    {
        // A populated Nullable<T> boxes as T, including flattened tuple elements.
        if (Nullable.GetUnderlyingType(parameterType) is { } underlyingParameter
            && argumentType.IsValueType && Nullable.GetUnderlyingType(argumentType) is null)
        {
            return TryInfer(underlyingParameter, argumentType, typeMapping, mode, exact);
        }

        // Direct generic parameter
        if (parameterType.IsGenericParameter)
        {
            // Reconstructed tuple elements follow the generator: a repeated type parameter keeps the candidate the
            // other converts to (#7481), otherwise the last occurrence wins.
            if (mode == InferenceMode.Structural)
            {
                var exactKeys = ExactBindings.GetOrCreateValue(typeMapping);
                if (exact)
                {
                    exactKeys.Add(parameterType);
                    typeMapping[parameterType] = argumentType;
                }
                else if (!(typeMapping.TryGetValue(parameterType, out var earlier) && earlier != argumentType
                           && (exactKeys.Contains(parameterType)
                               || TUnit.Core.Helpers.ReflectionTypeModel.Instance.HasImplicitConversion(argumentType, earlier))))
                {
                    typeMapping[parameterType] = argumentType;
                }

                return true;
            }
            if (typeMapping.TryGetValue(parameterType, out var existingMapping))
            {
                // Verify consistency
                if (existingMapping != argumentType)
                {
                    return false;
                }
            }
            else
            {
                typeMapping[parameterType] = argumentType;
            }
            return true;
        }

        // Array types
        if (parameterType.IsArray && argumentType.IsArray
            && parameterType.GetArrayRank() == argumentType.GetArrayRank())
        {
            return TryInfer(
                parameterType.GetElementType()!,
                argumentType.GetElementType()!,
                typeMapping, mode, exact: true);
        }

        // Generic types (e.g., List<T>, Dictionary<K,V>)
        if (parameterType.IsGenericType && argumentType.IsGenericType)
        {
            var paramGenericDef = parameterType.GetGenericTypeDefinition();
            var argGenericDef = argumentType.IsGenericTypeDefinition
                ? argumentType
                : argumentType.GetGenericTypeDefinition();

            // The tuple binder reconstructs a sole tuple argument across reference/value families.
            // Infer the corresponding elements first, as the source generator does.
            if (paramGenericDef == argGenericDef
                || TupleHelper.IsTupleType(parameterType) && TupleHelper.IsTupleType(argumentType))
            {
                var paramGenericArgs = parameterType.GetGenericArguments();
                var argGenericArgs = argumentType.GetGenericArguments();

                if (paramGenericArgs.Length == argGenericArgs.Length)
                {
                    for (var i = 0; i < paramGenericArgs.Length; i++)
                    {
                        // Candidates validate closed arguments after substitution. Tuple invocation
                        // converts closed elements, so neither path infers bindings from them.
                        if (!paramGenericArgs[i].ContainsGenericParameters
                            && (mode == InferenceMode.Candidate || TupleHelper.IsTupleType(parameterType)))
                            continue;
                        // A sole tuple is reconstructed with conversions. Match the generator's
                        // last-element inference through structurally matching tuple elements.
                        if (TupleHelper.IsTupleType(parameterType))
                        {
                            var parameterElement = paramGenericArgs[i];
                            var argumentElement = argGenericArgs[i];
                            if (Nullable.GetUnderlyingType(parameterElement) is { } nullableElement
                                && argumentElement.IsValueType)
                            {
                                parameterElement = nullableElement;
                                argumentElement = Nullable.GetUnderlyingType(argumentElement) ?? argumentElement;
                            }
                            if (parameterElement.IsGenericParameter)
                            {
                                if (!TryInfer(parameterElement, argumentElement, typeMapping,
                                        mode, exact)) return false;
                                continue;
                            }
                        }
                        // A tuple's elements keep its bound kind; other type arguments are exact.
                        if (!TryInfer(paramGenericArgs[i], argGenericArgs[i], typeMapping,
                            mode, exact || !TupleHelper.IsTupleType(parameterType)))
                        {
                            return false;
                        }
                    }
                    if (mode == InferenceMode.Structural) return true;
                    try
                    {
                        return SubstituteCandidateParameters(parameterType, typeMapping).IsAssignableFrom(argumentType);
                    }
                    catch (ArgumentException)
                    {
                        // Inferred arguments can violate this candidate's generic constraints.
                        // Reject it without preventing the caller from trying other candidates.
                        // Tuple/data-source generic arguments cannot contain pointer, byref, or
                        // byref-like types; candidates come from loaded runtime types, not TypeBuilder.
                        return false;
                    }
                }
            }
        }

        // A reconstructed tuple element may be a derived instance of an open generic base.
        if (parameterType is { IsGenericType: true, IsClass: true })
        {
            var parameterDefinition = parameterType.GetGenericTypeDefinition();
            for (var baseType = argumentType.BaseType; baseType is not null; baseType = baseType.BaseType)
            {
                if (!baseType.IsGenericType || baseType.GetGenericTypeDefinition() != parameterDefinition) continue;
                if (TryMergeCandidate(parameterType, baseType, typeMapping)) return true;
            }
        }

        // Handle case where parameter is a generic interface and argument implements it
        if (parameterType is { IsGenericType: true, IsInterface: true })
        {
            Dictionary<Type, Type>? agreedBindings = null;
            foreach (var candidate in AssemblyReferenceCache.GetInterfaces(argumentType))
            {
                if (!candidate.IsGenericType || candidate.GetGenericTypeDefinition() != parameterType.GetGenericTypeDefinition()) continue;
                var candidateBindings = new Dictionary<Type, Type>(typeMapping);
                if (!TryInfer(parameterType, candidate, candidateBindings, InferenceMode.Candidate)) continue;
                // Interface enumeration order differs between reflection and Roslyn. Only
                // accept candidates that infer the same complete set of bindings.
                if (agreedBindings is not null)
                {
                    if (agreedBindings.Count != candidateBindings.Count) return false;
                    foreach (var binding in candidateBindings)
                        if (!agreedBindings.TryGetValue(binding.Key, out var agreed)
                            || agreed != binding.Value) return false;
                }
                agreedBindings = candidateBindings;
            }
            if (agreedBindings is not null)
            {
                CommitCandidateBindings(typeMapping, agreedBindings, parameterType);
                return true;
            }
        }

        // A reconstructed element with no structural match contributes no bindings. Its
        // interface/base declaration may hide a compatible value, so defer the cast to invocation.
        // Interface/base candidate validation never overwrites bindings and remains strict.
        return mode == InferenceMode.Structural || parameterType.IsAssignableFrom(argumentType);
    }

    // Open candidate types are only rebuilt during reflection inference. Validate the entire
    // constructed type: assignability of its individual invariant arguments is insufficient.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Open generic tuple candidates are resolved only in reflection mode; source-generated tests are already closed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "Candidate definitions and inferred arguments come from the test parameter and data types already in use.")]
    private static Type SubstituteCandidateParameters(Type type, Dictionary<Type, Type> bindings)
    {
        if (!type.ContainsGenericParameters) return type;
        if (type.IsGenericParameter) return bindings.TryGetValue(type, out var bound) ? bound : type;
        if (type.IsArray)
        {
            var element = type.GetElementType()!;
            var substituted = SubstituteCandidateParameters(element, bindings);
            return type == element.MakeArrayType()
                ? substituted.MakeArrayType()
                : substituted.MakeArrayType(type.GetArrayRank());
        }
        if (type.IsGenericType)
        {
            var arguments = type.GetGenericArguments();
            for (var i = 0; i < arguments.Length; i++)
                arguments[i] = SubstituteCandidateParameters(arguments[i], bindings);
            return type.GetGenericTypeDefinition().MakeGenericType(arguments);
        }
        return type;
    }
}
