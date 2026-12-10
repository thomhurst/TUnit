namespace TUnit.TestProject.Bugs._7969;

// A test class nested in a generic class: its name in a tree-node filter path is "GenericOuter+Inner".
public class GenericOuter<T>
{
    [GenerateGenericTest(typeof(int))]
    public class Inner
    {
        [Test]
        public void Runs()
        {
        }
    }
}
