using TUnit.Core.Interfaces;

namespace TUnit.UnitTests;

public class ObsoleteGetterInjectionTests
{
    [Test, ClassDataSource<DerivedFixture>]
    public async Task Injects_Through_The_Inherited_Setter_When_The_Override_Retires_Only_The_Getter(DerivedFixture fixture)
    {
        await Assert.That(fixture.Peek()).IsNotNull();
    }

    public sealed class Dependency : IAsyncInitializer, IDisposable
    {
        public int InitializeCount;
        public int DisposeCount;
        public Task InitializeAsync()
        {
            InitializeCount++;
            return Task.CompletedTask;
        }

        public void Dispose() => DisposeCount++;
    }

    public class BaseFixture
    {
        protected Dependency? Stored;

        [ClassDataSource<Dependency>]
        public virtual Dependency? Child { get => Stored; set => Stored = value; }

        public Dependency? Peek() => Stored;
    }

    public sealed class DerivedFixture : BaseFixture
    {
        public override Dependency? Child
        {
            [Obsolete("Retired", true)] get => throw new InvalidOperationException("Retired getter was invoked");
            set => Stored = value;
        }
    }
}
