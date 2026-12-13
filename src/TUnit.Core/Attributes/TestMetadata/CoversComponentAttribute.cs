using System.Diagnostics.CodeAnalysis;

namespace TUnit.Core;

/// <summary>
/// Links a test, class or assembly to a component in tunit.impact.json.
/// TUnit Impact selects a test when any of its components changes.
/// This experimental API may change or be removed based on feedback.
/// </summary>
[Experimental("TUNITEXP002")]
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class CoversComponentAttribute(string component) : PropertyAttribute("TUnit.Impact.Component", component);
