using System.Reflection;
using System.Reflection.Emit;
using TUnit.Core.PropertyInjection;

namespace TUnit.UnitTests;

public class ClassMetadataHelperTests
{
    [Test]
    public async Task PropertiesAreDeclaredPublicAndReferBackToTheirClass()
    {
        var metadata = ClassMetadataHelper.GetOrCreateClassMetadata(typeof(Derived));
        await Assert.That(metadata.Properties.Length).IsEqualTo(2);
        var instance = new Derived();
        var value = metadata.Properties.Single(p => p.Name == nameof(Derived.Value));
        await Assert.That(value.Getter(instance)).IsEqualTo("derived");
        await Assert.That(value.ReflectionInfo.DeclaringType).IsEqualTo(typeof(Derived));
        await Assert.That(ReferenceEquals(value.ClassMetadata, metadata)).IsTrue();
        await Assert.That(ReferenceEquals(value.ContainingTypeMetadata, metadata)).IsTrue();
        var count = metadata.Properties.Single(p => p.Name == nameof(Derived.Count));
        await Assert.That(count.IsStatic).IsTrue();
        await Assert.That(count.Getter(null)).IsEqualTo(42);
        await Assert.That(ReferenceEquals(metadata, ClassMetadataHelper.GetOrCreateClassMetadata(typeof(Derived)))).IsTrue();
    }

    [Test]
    public async Task InjectionFirstPopulatesTheSharedClassCache()
    {
        var data = DataGeneratorMetadataCreator.CreateForPropertyInjection(
            typeof(Injected).GetProperty(nameof(Injected.Value))!, typeof(Injected), null,
            new ArgumentsAttribute("injected"), "metadata-regression");
        var property = (PropertyMetadata)data.MembersToGenerate.Single();
        var metadata = property.ClassMetadata;
        await Assert.That(metadata.Properties.Length).IsEqualTo(1);
        await Assert.That(metadata.Properties[0].Getter(new Injected())).IsEqualTo("injected");
        await Assert.That(ReferenceEquals(metadata.Properties[0].ClassMetadata, metadata)).IsTrue();
        await Assert.That(ReferenceEquals(metadata, ClassMetadataHelper.GetOrCreateClassMetadata(typeof(Injected)))).IsTrue();
    }

    [Test]
    public async Task NullableContextAppliesWhenThePropertyHasNoExplicitAnnotation()
    {
        var metadata = ClassMetadataHelper.GetOrCreateClassMetadata(typeof(NullableContextFixture));
        await Assert.That(metadata.Properties.Single().IsNullable).IsTrue();
    }

    [Test]
    [Arguments("Hidden", "hidden")]
    [Arguments("EqualityContract", "equality")]
    public async Task OmittedPropertiesRetainTheirReflectionMetadata(string name, string value)
    {
        var property = typeof(OmittedProperties).GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        var metadata = ClassMetadataHelper.GetPropertyMetadata(property);
        var declaringClass = ClassMetadataHelper.GetOrCreateClassMetadata(typeof(OmittedProperties));

        await Assert.That(declaringClass.Properties).IsEmpty();
        await Assert.That(metadata.ReflectionInfo).IsEqualTo(property);
        await Assert.That(metadata.Type).IsEqualTo(typeof(string));
        await Assert.That(metadata.IsStatic).IsTrue();
        await Assert.That(metadata.IsNullable).IsTrue();
        await Assert.That(metadata.Getter(null)).IsEqualTo(value);
        await Assert.That(ReferenceEquals(metadata.ClassMetadata, declaringClass)).IsTrue();
        await Assert.That(ReferenceEquals(metadata.ContainingTypeMetadata, declaringClass)).IsTrue();
    }

    [Test]
    public async Task PropertyMetadataDescribesTheDeclaringTypeWhenAnotherAssemblySharesItsFullName()
    {
        var first = DefineTypeWithSharedName("First", typeof(int)).GetProperty("Value")!;
        var second = DefineTypeWithSharedName("Second", typeof(string)).GetProperty("Value")!;

        foreach (var property in new[] { first, second })
        {
            var metadata = ClassMetadataHelper.GetPropertyMetadata(property);
            await Assert.That(metadata.ReflectionInfo).IsEqualTo(property);
            await Assert.That(metadata.Type).IsEqualTo(property.PropertyType);
            await Assert.That(metadata.ContainingTypeMetadata.Type).IsEqualTo(property.DeclaringType!);
        }
    }

    private static Type DefineTypeWithSharedName(string assemblyName, Type propertyType)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assemblyName), AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule(assemblyName).DefineType("SharedName.Fixtures", TypeAttributes.Public);
        var getter = type.DefineMethod("get_Value", MethodAttributes.Public | MethodAttributes.Static, propertyType, null);
        var il = getter.GetILGenerator();
        il.Emit(OpCodes.Newobj, typeof(NotSupportedException).GetConstructor(Type.EmptyTypes)!);
        il.Emit(OpCodes.Throw);
        type.DefineProperty("Value", PropertyAttributes.None, propertyType, null).SetGetMethod(getter);
        return type.CreateType()!;
    }

    public class OmittedProperties
    {
        private static string? Hidden => "hidden";
        public static string? EqualityContract => "equality";
    }

    public class NullableContextFixture
    {
        public string? Value => null;
    }

    public class Injected
    {
        public string Value => "injected";
    }

    public class Base
    {
        public string Inherited => "inherited";
    }

    public class Derived : Base
    {
        public string Value => "derived";
        public static int Count => 42;
        private string Hidden => "hidden";
    }
}
