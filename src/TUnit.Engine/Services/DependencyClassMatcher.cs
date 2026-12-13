using TUnit.Core;

namespace TUnit.Engine.Services;

/// <summary>
/// Type-level dependency checks for filtered discovery, which builds only the classes a filter can match plus
/// the classes their tests depend on (#7969).
/// </summary>
internal static class DependencyClassMatcher
{
    /// <summary>
    /// Whether tests of <paramref name="candidate"/> could satisfy a dependency on <paramref name="dependencyClass"/>.
    /// <see cref="TestDependency.Matches"/> accepts the dependency class and its subclasses, and for a generic class
    /// any construction of it. Discovery can see generic classes as their definitions, so this compares
    /// definitions, which may select more than the dependency needs but never less.
    /// </summary>
    public static bool CouldSatisfy(Type candidate, Type dependencyClass)
    {
        var target = dependencyClass.IsGenericType ? dependencyClass.GetGenericTypeDefinition() : dependencyClass;

        for (var current = candidate; current != null; current = current.BaseType)
        {
            if (current == target || (current.IsGenericType && current.GetGenericTypeDefinition() == target))
            {
                return true;
            }
        }

        return target.IsInterface && target.IsAssignableFrom(candidate);
    }

    /// <summary>
    /// The classes named by the dependencies of already-collected tests, such as dynamic tests, whose
    /// <see cref="DependsOnAttribute"/> can be supplied at run time rather than declared.
    /// </summary>
    public static List<Type> GetDependencyClasses(IEnumerable<TestMetadata> tests)
    {
        var classes = new List<Type>();

        foreach (var test in tests)
        {
            foreach (var dependency in test.Dependencies)
            {
                // A dependency without a class names a test of the dependent's own class.
                classes.Add(dependency.ClassType ?? test.TestClassType);
            }
        }

        return classes;
    }
}
