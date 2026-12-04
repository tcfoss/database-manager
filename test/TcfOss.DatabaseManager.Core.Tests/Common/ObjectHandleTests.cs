using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;

namespace TcfOss.DatabaseManager.Core.Tests.Common;

public class ObjectHandleTests
{
    private static readonly CatalogIdentifier s_catalog = new("def");
    private static readonly SchemaIdentifier s_schema = new("myschema", s_catalog);

    private static ObjectHandle GetObjectHandle(string catalog, string schema, string name)
    {
        return new ObjectHandle(catalog, schema, name);
    }

    // === Create from ObjectName (SqlValueList overload) ===

    [Fact]
    public void Create_From_ObjectName_Three_Parts()
    {
        var name = new ObjectName([
            new Identifier("cat"),
            new Identifier("sch"),
            new Identifier("tbl"),
        ]);

        ObjectHandle result = ObjectHandle.Create(name, s_schema, NameHandling.None);

        Assert.Equal("cat", result.Catalog);
        Assert.Equal("sch", result.Schema);
        Assert.Equal("tbl", result.Name);
    }

    [Fact]
    public void Create_From_ObjectName_Overload()
    {
        var name = new ObjectName([new Identifier("tbl")]);

        ObjectHandle result = ObjectHandle.Create(name, s_schema, NameHandling.None);

        Assert.Equal("def", result.Catalog);
        Assert.Equal("myschema", result.Schema);
        Assert.Equal("tbl", result.Name);
    }

    [Fact]
    public void Create_From_SqlValueList_Empty_Throws()
    {
        SqlValueList<Identifier> parts = [];

        Assert.Throws<IdentifierMismatchException.IdentifierLengthException>(() => ObjectHandle.Create(parts, s_schema, NameHandling.None));
    }


    // === Comparison operators ===

    [Fact]
    public void CompareTo_Catalog_Differs()
    {
        ObjectHandle a = GetObjectHandle("aaa", "schema", "name");
        ObjectHandle b = GetObjectHandle("zzz", "schema", "name");

        Assert.True(a.CompareTo(b) < 0);
        Assert.True(b.CompareTo(a) > 0);
    }

    [Fact]
    public void CompareTo_Schema_Differs()
    {
        ObjectHandle a = GetObjectHandle("cat", "aaa", "name");
        ObjectHandle b = GetObjectHandle("cat", "zzz", "name");

        Assert.True(a.CompareTo(b) < 0);
    }

    [Fact]
    public void CompareTo_Equal()
    {
        ObjectHandle a = GetObjectHandle("cat", "sch", "tbl");
        ObjectHandle b = GetObjectHandle("cat", "sch", "tbl");

        Assert.Equal(0, a.CompareTo(b));
    }

    [Fact]
    public void LessThan_Operator()
    {
        ObjectHandle a = GetObjectHandle("a", "s", "n");
        ObjectHandle b = GetObjectHandle("b", "s", "n");
        ObjectHandle a2 = GetObjectHandle("a", "s", "n");

        Assert.True(a < b);
        Assert.False(b < a);
        Assert.False(a < a2);
    }

    [Fact]
    public void LessThanOrEqual_Operator()
    {
        ObjectHandle a = GetObjectHandle("a", "s", "n");
        ObjectHandle b = GetObjectHandle("b", "s", "n");
        ObjectHandle a2 = GetObjectHandle("a", "s", "n");

        Assert.True(a <= b);
        Assert.True(a <= a2);
        Assert.False(b <= a);
    }

    [Fact]
    public void GreaterThan_Operator()
    {
        ObjectHandle a = GetObjectHandle("a", "s", "n");
        ObjectHandle b = GetObjectHandle("b", "s", "n");
        ObjectHandle a2 = GetObjectHandle("a", "s", "n");

        Assert.True(b > a);
        Assert.False(a > b);
        Assert.False(a > a2);
    }

    [Fact]
    public void GreaterThanOrEqual_Operator()
    {
        ObjectHandle a = GetObjectHandle("a", "s", "n");
        ObjectHandle b = GetObjectHandle("b", "s", "n");
        ObjectHandle a2 = GetObjectHandle("a", "s", "n");

        Assert.True(b >= a);
        Assert.True(a >= a2);
        Assert.False(a >= b);
    }

    [Theory]
    [InlineData("Tbl")]
    [InlineData("Other.Tbl")]
    [InlineData("Cat.Other.Tbl")]
    public void Create_PreservesNameScopeWithoutApplyingIdentifierNormalization(string name)
    {
        var objectName = new ObjectName([.. name.Split('.').Select(part => new Identifier(part))]);
        ObjectHandle unscoped = ObjectHandle.Create(objectName, s_schema, NameHandling.Lowercase);
        ObjectHandle expected = unscoped with { NameScope = "Type" };

        Assert.Equal(expected, ObjectHandle.Create(objectName, s_schema, NameHandling.Lowercase, "Type"));
        Assert.Equal(expected, ObjectHandle.Create(objectName.Values, s_schema, NameHandling.Lowercase, "Type"));
        ObjectIdentifier identifier = ObjectIdentifier.FromObjectName(objectName, s_schema, null);
        Assert.Equal(expected, ObjectHandle.Create(identifier, NameHandling.Lowercase, "Type"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("type")]
    public void NameScope_DistinguishesDictionaryAndSortedSetKeys(string? otherScope)
    {
        var handle = new ObjectHandle("cat", "sch", "name", "Type");
        ObjectHandle other = handle with { NameScope = otherScope };
        var dictionary = new Dictionary<ObjectHandle, int> { [handle] = 1, [other] = 2 };
        var sorted = new SortedSet<ObjectHandle> { handle, other };

        Assert.NotEqual(handle, other);
        Assert.Equal(1, dictionary[handle]);
        Assert.Equal(2, dictionary[other]);
        Assert.Equal(2, sorted.Count);
        Assert.NotEqual(0, handle.CompareTo(other));
        Assert.Equal(-Math.Sign(handle.CompareTo(other)), Math.Sign(other.CompareTo(handle)));
        Assert.Equal(0, handle.CompareTo(handle with { }));
    }
}
