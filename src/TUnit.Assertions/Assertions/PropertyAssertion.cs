using System.Linq.Expressions;
using TUnit.Assertions.Conditions;
using TUnit.Assertions.Core;
using TUnit.Assertions.Extensions;

namespace TUnit.Assertions.Assertions;

/// <summary>
/// Result type for property assertions that allows fluent chaining.
/// After asserting on a property, returns to the parent object context.
/// </summary>
/// <typeparam name="TObject">The parent object type</typeparam>
/// <typeparam name="TProperty">The property type</typeparam>
public class PropertyAssertion<TObject, TProperty>
{
    private readonly AssertionContext<TObject> _parentContext;
    private readonly AssertionContext<TProperty> _propertyContext;
    private readonly string _propertyName;

    internal PropertyAssertion(
        AssertionContext<TObject> parentContext,
        AssertionContext<TProperty> propertyContext,
        string propertyName)
    {
        _parentContext = parentContext;
        _propertyContext = propertyContext;
        _propertyName = propertyName;
    }

    /// <summary>
    /// Asserts that the property value is equal to the expected value.
    /// Returns back to the parent object context for further assertions.
    /// Example: await Assert.That(obj).HasProperty(x => x.Name).IsEqualTo("expected").And...
    /// </summary>
    public PropertyAssertionResult<TObject> IsEqualTo(TProperty expected)
    {
        _parentContext.ExpressionBuilder.Append($".IsEqualTo({expected})");

        var assertion = new Conditions.EqualsAssertion<TProperty>(_propertyContext, expected);
        var erasedAssertion = new Conditions.TypeErasedAssertion<TProperty>(assertion);

        return new PropertyAssertionResult<TObject>(_parentContext, erasedAssertion);
    }

    /// <summary>
    /// Asserts that the property value is not equal to the expected value.
    /// Returns back to the parent object context for further assertions.
    /// </summary>
    public PropertyAssertionResult<TObject> IsNotEqualTo(TProperty expected)
    {
        _parentContext.ExpressionBuilder.Append($".IsNotEqualTo({expected})");

        var assertion = new Conditions.NotEqualsAssertion<TProperty>(_propertyContext, expected);
        var erasedAssertion = new Conditions.TypeErasedAssertion<TProperty>(assertion);

        return new PropertyAssertionResult<TObject>(_parentContext, erasedAssertion);
    }

    /// <summary>
    /// Asserts that the property value is null.
    /// Returns back to the parent object context for further assertions.
    /// </summary>
    public PropertyAssertionResult<TObject> IsNull()
    {
        _parentContext.ExpressionBuilder.Append(".IsNull()");

        var assertion = new TValue_IsNull_Assertion<TProperty>(_propertyContext);
        var erasedAssertion = new Conditions.TypeErasedAssertion<TProperty>(assertion);

        return new PropertyAssertionResult<TObject>(_parentContext, erasedAssertion);
    }

    /// <summary>
    /// Asserts that the property value is not null.
    /// Returns back to the parent object context for further assertions.
    /// </summary>
    public PropertyAssertionResult<TObject> IsNotNull()
    {
        _parentContext.ExpressionBuilder.Append(".IsNotNull()");

        var assertion = new Conditions.NotNullAssertion<TProperty>(_propertyContext);
        var erasedAssertion = new Conditions.TypeErasedAssertion<TProperty>(assertion);

        return new PropertyAssertionResult<TObject>(_parentContext, erasedAssertion);
    }
}

/// <summary>
/// Result of a property assertion that can be chained back to the parent object.
/// Allows continuing assertions on the parent object after asserting on a property.
/// </summary>
/// <typeparam name="TObject">The parent object type</typeparam>
public class PropertyAssertionResult<TObject> : IAssertionSource<TObject>
{
    public AssertionContext<TObject> Context { get; }
    private readonly Assertion<object?> _propertyAssertion;
    private readonly Func<Task> _queuedCheck;

    internal PropertyAssertionResult(AssertionContext<TObject> parentContext, Assertion<object?> propertyAssertion)
    {
        Context = parentContext;
        _propertyAssertion = propertyAssertion;

        // Queue the property assertion to be executed
        var previousPreWork = Context.PendingPreWork;
        _queuedCheck = async () =>
        {
            if (previousPreWork != null)
            {
                await previousPreWork();
            }
            await _propertyAssertion.AssertAsync();
        };
        Context.PendingPreWork = _queuedCheck;
    }

    /// <summary>
    /// Asserts that the parent object is of the specified type and returns an assertion on the casted value.
    /// Example: await Assert.That(obj).HasProperty(x => x.Name).IsEqualTo("test").IsTypeOf<DerivedClass>();
    /// </summary>
    public TypeOfAssertion<TObject, TExpected> IsTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsTypeOf<{typeof(TExpected).Name}>()");
        return new TypeOfAssertion<TObject, TExpected>(Context);
    }

    public IsAssignableToAssertion<TTarget, TObject> IsAssignableTo<TTarget>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableTo<{typeof(TTarget).Name}>()");
        return new IsAssignableToAssertion<TTarget, TObject>(Context);
    }

    public IsNotAssignableToAssertion<TTarget, TObject> IsNotAssignableTo<TTarget>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableTo<{typeof(TTarget).Name}>()");
        return new IsNotAssignableToAssertion<TTarget, TObject>(Context);
    }

    public IsAssignableFromAssertion<TSource, TObject> IsAssignableFrom<TSource>()
    {
        Context.ExpressionBuilder.Append($".IsAssignableFrom<{typeof(TSource).Name}>()");
        return new IsAssignableFromAssertion<TSource, TObject>(Context);
    }

    public IsNotAssignableFromAssertion<TSource, TObject> IsNotAssignableFrom<TSource>()
    {
        Context.ExpressionBuilder.Append($".IsNotAssignableFrom<{typeof(TSource).Name}>()");
        return new IsNotAssignableFromAssertion<TSource, TObject>(Context);
    }

    /// <summary>
    /// Asserts that the parent object is NOT of the specified type.
    /// Example: await Assert.That(obj).HasProperty(x => x.Name).IsEqualTo("test").IsNotTypeOf<BaseClass>();
    /// </summary>
    public IsNotTypeOfAssertion<TObject, TExpected> IsNotTypeOf<TExpected>()
    {
        Context.ExpressionBuilder.Append($".IsNotTypeOf<{typeof(TExpected).Name}>()");
        return new IsNotTypeOfAssertion<TObject, TExpected>(Context);
    }

    /// <summary>
    /// Enables await syntax by executing the property assertion and returning the parent object.
    /// </summary>
    public System.Runtime.CompilerServices.TaskAwaiter<TObject?> GetAwaiter()
    {
        return ExecuteAsync().GetAwaiter();
    }

    private async Task<TObject?> ExecuteAsync()
    {
        // Awaited directly, this check is removed from the parent's pre-work first. An assertion linked before
        // HasProperty runs the parent's pre-work before its own check, so it would run this check a second time,
        // ahead of itself.
        if (ReferenceEquals(Context.PendingPreWork, _queuedCheck))
        {
            Context.PendingPreWork = null;
        }

        await _propertyAssertion.AssertAsync();

        var (parentValue, _) = await Context.GetAsync();
        return parentValue;
    }
}
