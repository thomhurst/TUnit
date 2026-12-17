using System;
using System.Collections.Generic;

namespace TUnit.Inference;

// Linked into the engine, the analyzers and every generator variant (see ITypeModel). This is the one
// implementation of "which type does each type parameter take when these values bind to these parameters",
// used by method rows, class rows and constructor rows in both discovery modes and by TUnit0001.
//
// Rules (documented in docs/internal/generic-method-inference.md, "Class rows and row shape"):
// - Structure is matched recursively through arrays (same rank), Nullable<T> (a non-nullable value binds to T?),
//   and constructed generics with the same definition. A constructed parameter type that the argument type
//   does not share also matches through the argument's base classes and interfaces (List<int> binds to
//   IEnumerable<T>), requiring all successful matches to agree.
// - Parts of the parameter type that mention no target type parameter do not constrain inference. Callers
//   that need them checked pass requireAssignableClosedParts.
// - As in C# method type inference, a bare value (or a value bound to T?) gives a lower bound, while a type
//   argument of a constructed generic or an array element gives an exact bound: List<int> and List<long>
//   never unify to one List<T>. A type parameter takes its exact bound when it has one (all exact bounds must
//   agree and every lower bound must convert to it), otherwise the lower bound every other lower bound
//   converts to implicitly ((T a, T b) with (int, long) infers long). Without such a type the row does not unify.
internal static class GenericTypeUnifier
{
    internal sealed class Bindings<TType> where TType : class
    {
        private readonly IEqualityComparer<TType> _comparer;
        private readonly List<Entry> _entries = [];

        private readonly struct Entry(TType parameter, List<TType> lower, List<TType> exact)
        {
            internal TType Parameter { get; } = parameter;
            internal List<TType> Lower { get; } = lower;
            internal List<TType> Exact { get; } = exact;
        }

        internal Bindings(IEqualityComparer<TType> comparer) => _comparer = comparer;

        internal int Count => _entries.Count;

        internal void Add(TType typeParameter, TType candidate, bool exact = false)
        {
            var index = IndexOf(typeParameter);
            if (index < 0)
            {
                index = Count;
                _entries.Add(new Entry(typeParameter, [], []));
            }

            var entry = _entries[index];
            AddDistinct(exact ? entry.Exact : entry.Lower, candidate);
        }

        private void AddDistinct(List<TType> list, TType candidate)
        {
            foreach (var existing in list)
            {
                if (_comparer.Equals(existing, candidate))
                {
                    return;
                }
            }

            list.Add(candidate);
        }

        internal bool Contains(TType typeParameter) => IndexOf(typeParameter) >= 0;

        // Unification only appends distinct bounds and new parameters. Each nested search owns its counts.
        internal void Save(Span<(int Lower, int Exact)> counts)
        {
            for (var i = 0; i < Count; i++)
            {
                counts[i] = (_entries[i].Lower.Count, _entries[i].Exact.Count);
            }
        }

        internal void Restore(ReadOnlySpan<(int Lower, int Exact)> counts)
        {
            _entries.RemoveRange(counts.Length, Count - counts.Length);
            for (var i = 0; i < counts.Length; i++)
            {
                var entry = _entries[i];
                var (lower, exact) = counts[i];
                entry.Lower.RemoveRange(lower, entry.Lower.Count - lower);
                entry.Exact.RemoveRange(exact, entry.Exact.Count - exact);
            }
        }

        // Only needed if another matching supertype follows a successful one.
        internal Bindings<TType> CopyOriginal(ReadOnlySpan<(int Lower, int Exact)> counts)
        {
            var copy = new Bindings<TType>(_comparer);
            for (var i = 0; i < counts.Length; i++)
            {
                var entry = _entries[i];
                copy._entries.Add(new Entry(entry.Parameter, entry.Lower.GetRange(0, counts[i].Lower),
                    entry.Exact.GetRange(0, counts[i].Exact)));
            }

            return copy;
        }

        internal TType ParameterAt(int index) => _entries[index].Parameter;

        internal bool SameAs(Bindings<TType> other)
        {
            if (other.Count != Count)
            {
                return false;
            }

            foreach (var entry in _entries)
            {
                var j = other.IndexOf(entry.Parameter);
                if (j < 0 || !SameSet(entry.Lower, other._entries[j].Lower) || !SameSet(entry.Exact, other._entries[j].Exact))
                {
                    return false;
                }
            }

            return true;
        }

        private bool SameSet(List<TType> left, List<TType> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            foreach (var item in left)
            {
                var found = false;
                foreach (var candidate in right)
                {
                    if (_comparer.Equals(item, candidate))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    return false;
                }
            }

            return true;
        }

        internal List<TType> LowerBoundsAt(int index) => _entries[index].Lower;

        internal List<TType> ExactBoundsAt(int index) => _entries[index].Exact;

        private int IndexOf(TType typeParameter)
        {
            for (var i = 0; i < Count; i++)
            {
                if (_comparer.Equals(_entries[i].Parameter, typeParameter))
                {
                    return i;
                }
            }

            return -1;
        }
    }

    /// <param name="isTarget">
    /// The type parameters to infer. Others (for example method type parameters while inferring a class)
    /// are treated as unknown and bind to anything. Null infers every type parameter.
    /// </param>
    /// <param name="closedPartConvert">
    /// With <paramref name="requireAssignableClosedParts"/>, how a lower-bound closed part (a bare value or a tuple
    /// element) must convert; implicit conversions when null. Exact positions always require identity.
    /// </param>
    internal static bool TryUnify<TType>(ITypeModel<TType> model, TType parameterType, TType? argumentType,
        Bindings<TType> bindings, System.Func<TType, bool>? isTarget = null, bool requireAssignableClosedParts = false,
        System.Func<TType, TType, bool>? closedPartConvert = null)
        where TType : class
        => TryUnify(model, parameterType, argumentType, bindings, isTarget, requireAssignableClosedParts, exact: false, closedPartConvert);

    private static bool TryUnify<TType>(ITypeModel<TType> model, TType parameterType, TType? argumentType,
        Bindings<TType> bindings, System.Func<TType, bool>? isTarget, bool requireAssignableClosedParts, bool exact,
        System.Func<TType, TType, bool>? closedPartConvert)
        where TType : class
    {
        // A null value has no type to infer from; the binder checks that the parameter accepts null.
        if (argumentType is null)
        {
            return true;
        }

        if (model.IsTypeParameter(parameterType))
        {
            if (isTarget is null || isTarget(parameterType))
            {
                bindings.Add(parameterType, argumentType, exact);
            }

            return true;
        }

        if (!Mentions(model, parameterType, isTarget))
        {
            return !requireAssignableClosedParts
                   || (exact ? model.Comparer.Equals(argumentType, parameterType)
                       : closedPartConvert is not null ? closedPartConvert(argumentType, parameterType)
                       : model.HasImplicitConversion(argumentType, parameterType));
        }

        if (model.TryGetNullableUnderlying(parameterType, out var underlyingParameter)
            && !model.TryGetNullableUnderlying(argumentType, out _))
        {
            return TryUnify(model, underlyingParameter, argumentType, bindings, isTarget, requireAssignableClosedParts, exact, closedPartConvert);
        }

        if (model.TryGetArray(parameterType, out var parameterElement, out var parameterRank))
        {
            return model.TryGetArray(argumentType, out var argumentElement, out var argumentRank)
                   && argumentRank == parameterRank
                   && TryUnify(model, parameterElement, argumentElement, bindings, isTarget, requireAssignableClosedParts, exact: true, closedPartConvert);
        }

        if (!model.TryGetConstructed(parameterType, out var parameterDefinition, out var parameterArguments))
        {
            return false;
        }

        // The same definition either unifies here or nowhere: a type's base classes and interfaces never share its own
        // definition. Returning keeps a partial match from leaking bindings into a supertype search.
        if (model.TryGetConstructed(argumentType, out var argumentDefinition, out _)
            && model.Comparer.Equals(argumentDefinition, parameterDefinition))
        {
            return TryUnifyConstructed(model, parameterDefinition, parameterArguments, argumentType, bindings, isTarget, requireAssignableClosedParts, exact, closedPartConvert);
        }

        // Every supertype with the parameter's definition must agree, as the generator's and reflection's tuple
        // candidates require, so the result never depends on enumeration order. Disagreeing supertypes (an object
        // implementing both ITag<int> and ITag<string>) are ambiguous and do not unify.
        Span<(int Lower, int Exact)> counts = bindings.Count <= 8
            ? stackalloc (int, int)[bindings.Count]
            : new (int, int)[bindings.Count];
        bindings.Save(counts);
        var matched = false;
        Bindings<TType>? scratch = null;
        foreach (var supertype in model.GetSupertypes(argumentType))
        {
            if (!model.TryGetConstructed(supertype, out var supertypeDefinition, out _)
                || !model.Comparer.Equals(supertypeDefinition, parameterDefinition))
            {
                continue;
            }

            // Keep the first success in place. Compare later matches against it from the same starting bounds.
            var attempt = matched ? (scratch ??= bindings.CopyOriginal(counts)) : bindings;
            if (!TryUnifyConstructed(model, parameterDefinition, parameterArguments, supertype, attempt, isTarget, requireAssignableClosedParts, exact, closedPartConvert))
            {
                attempt.Restore(counts);
                continue;
            }

            if (!matched)
            {
                matched = true;
            }
            else if (!bindings.SameAs(attempt))
            {
                bindings.Restore(counts);
                return false;
            }
            else
            {
                attempt.Restore(counts);
            }
        }

        return matched;
    }

    /// <summary>
    /// The type each bound type parameter takes, or false when one of them has candidates with no common type.
    /// </summary>
    internal static bool TryResolve<TType>(ITypeModel<TType> model, Bindings<TType> bindings,
        out Dictionary<TType, TType> resolved)
        where TType : class
    {
        resolved = new Dictionary<TType, TType>(bindings.Count, model.Comparer);
        for (var i = 0; i < bindings.Count; i++)
        {
            if (Resolve(model, bindings.ExactBoundsAt(i), bindings.LowerBoundsAt(i)) is not { } best)
            {
                return false;
            }

            resolved[bindings.ParameterAt(i)] = best;
        }

        return true;
    }

    private static TType? Resolve<TType>(ITypeModel<TType> model, List<TType> exactBounds, List<TType> lowerBounds)
        where TType : class
    {
        if (exactBounds.Count == 0)
        {
            return BestCommonType(model, lowerBounds);
        }

        if (exactBounds.Count > 1)
        {
            return null;
        }

        var exact = exactBounds[0];
        foreach (var lower in lowerBounds)
        {
            if (!model.Comparer.Equals(lower, exact) && !model.HasImplicitConversion(lower, exact))
            {
                return null;
            }
        }

        return exact;
    }

    /// <summary>The candidate every other candidate converts to implicitly; the first such one when several do.</summary>
    internal static TType? BestCommonType<TType>(ITypeModel<TType> model, IReadOnlyList<TType> candidates)
        where TType : class
    {
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        // The single candidate every other converts to. Two distinct candidates that each accept the rest (user-defined
        // conversions in both directions) are ambiguous, so the result never depends on enumeration order.
        TType? best = null;
        foreach (var candidate in candidates)
        {
            var accepted = true;
            foreach (var other in candidates)
            {
                if (!ReferenceEquals(other, candidate) && !model.Comparer.Equals(other, candidate)
                    && !model.HasImplicitConversion(other, candidate))
                {
                    accepted = false;
                    break;
                }
            }

            if (accepted)
            {
                if (best is not null && !model.Comparer.Equals(best, candidate))
                {
                    return null;
                }

                best = candidate;
            }
        }

        return best;
    }

    internal static bool Mentions<TType>(ITypeModel<TType> model, TType type, System.Func<TType, bool>? isTarget)
        where TType : class
    {
        if (model.IsTypeParameter(type))
        {
            return isTarget is null || isTarget(type);
        }

        if (model.TryGetArray(type, out var element, out _))
        {
            return Mentions(model, element, isTarget);
        }

        if (model.TryGetConstructed(type, out _, out var typeArguments))
        {
            foreach (var typeArgument in typeArguments)
            {
                if (Mentions(model, typeArgument, isTarget))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryUnifyConstructed<TType>(ITypeModel<TType> model, TType parameterDefinition,
        IReadOnlyList<TType> parameterArguments, TType argumentType, Bindings<TType> bindings,
        System.Func<TType, bool>? isTarget, bool requireAssignableClosedParts, bool exact,
        System.Func<TType, TType, bool>? closedPartConvert)
        where TType : class
    {
        if (!model.TryGetConstructed(argumentType, out var argumentDefinition, out var argumentArguments)
            || !model.Comparer.Equals(parameterDefinition, argumentDefinition)
            || argumentArguments.Count != parameterArguments.Count)
        {
            return false;
        }

        // Type arguments are matched invariantly; covariant interfaces are reached through the supertype search. A tuple's
        // elements are row columns that the binder converts one by one, so they keep the tuple's own bound: (T, T) with
        // (int, long) infers long, while List<(T, T)> still needs exact element types (#7481).
        var elementExact = !model.IsTupleDefinition(parameterDefinition) || exact;
        for (var i = 0; i < parameterArguments.Count; i++)
        {
            if (!TryUnify(model, parameterArguments[i], argumentArguments[i], bindings, isTarget, requireAssignableClosedParts, elementExact, closedPartConvert))
            {
                return false;
            }
        }

        return true;
    }
}
