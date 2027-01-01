using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgStorageDefaultsTests
{
    private static readonly ObjectIdentifier s_parentName = ObjectIdentifier.FromStrings("catalog", "public", "parent");

    [Theory]
    [InlineData(false, "heap")]
    [InlineData(true, null)]
    public void GetTableAccessMethod_ParentWithoutAccessMethod_UsesServerDefaultUnlessPartitioned(bool partitioned, string? expected)
    {
        PgServerDefaults defaults = GetDefaults(tablespace: null);
        var parent = new PgTable(s_parentName, []);

        Assert.Equal(expected, PgStorageDefaults.GetTableAccessMethod(defaults, partitioned, parent)?.Name);
    }

    [Fact]
    public void GetTableStorage_ParentWithStorage_InheritsParentAccessMethodAndTablespace()
    {
        PgServerDefaults defaults = GetDefaults(tablespace: new Identifier("fast"));
        var parent = new PgTable(s_parentName, []) { AccessMethod = new Identifier("columnar"), Tablespace = new Identifier("archive") };

        Assert.Equal("columnar", PgStorageDefaults.GetTableAccessMethod(defaults, false, parent)?.Name);
        Assert.Equal("archive", PgStorageDefaults.GetTableTablespace(defaults, false, parent)?.Name);
    }

    [Theory]
    [InlineData("fast", false, "fast")]
    [InlineData("fast", true, "fast")]
    [InlineData(null, false, "pg_default")]
    [InlineData(null, true, null)]
    public void GetTableTablespace_ParentWithoutTablespace_UsesDefaultTablespace(string? tablespace, bool partitioned, string? expected)
    {
        PgServerDefaults defaults = GetDefaults(tablespace == null ? null : new Identifier(tablespace));
        var parent = new PgTable(s_parentName, []);

        Assert.Equal(expected, PgStorageDefaults.GetTableTablespace(defaults, partitioned, parent)?.Name);
    }

    [Theory]
    [InlineData(true, true, null, null)]
    [InlineData(false, true, "heap", "pg_default")]
    [InlineData(true, false, "heap", "pg_default")]
    public void TableStatement_OmitsStorageOnlyWhenEnabledAndDefaultsAvailable(
        bool omit, bool hasDefaults, string? accessMethod, string? tablespace)
    {
        var table = new PgTable(s_parentName, [])
        {
            AccessMethod = new Identifier("heap"),
            Tablespace = new Identifier("pg_default")
        };
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: omit, includeServerDefaults: hasDefaults);

        CreateTable statement = table.ToCreateStatement(true, manager);

        Assert.Equal(accessMethod, statement.PgOptions?.AccessMethod?.Name);
        Assert.Equal(tablespace, statement.PgOptions?.Tablespace?.Name);
    }

    [Fact]
    public void TableStatement_KeepsNonDefaultStorage()
    {
        var table = new PgTable(s_parentName, [])
        {
            AccessMethod = new Identifier("columnar"),
            Tablespace = new Identifier("archive")
        };

        CreateTable statement = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: true, includeServerDefaults: true));

        Assert.Equal("columnar", statement.PgOptions?.AccessMethod?.Name);
        Assert.Equal("archive", statement.PgOptions?.Tablespace?.Name);
    }

    [Fact]
    public void PartitionedTableStatement_DoesNotTreatPhysicalTableDefaultsAsItsDefaults()
    {
        var table = new PgTable(s_parentName, [])
        {
            PartitionBy = new PgPartitioning(PgPartitionStrategy.List, []),
            AccessMethod = new Identifier("heap"),
            Tablespace = new Identifier("pg_default")
        };

        CreateTable statement = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: true, includeServerDefaults: true));

        Assert.Equal("heap", statement.PgOptions?.AccessMethod?.Name);
        Assert.Equal("pg_default", statement.PgOptions?.Tablespace?.Name);
    }

    [Theory]
    [InlineData("matching", null, null)]
    [InlineData("missing", "columnar", "archive")]
    [InlineData("different", "columnar", "archive")]
    public void PartitionStatement_RequiresMatchingParentToOmitInheritedStorage(string parentKind, string? accessMethod, string? tablespace)
    {
        var parent = new PgTable(s_parentName, [])
        {
            AccessMethod = new Identifier("columnar"),
            Tablespace = new Identifier("archive")
        };
        var partition = new PgTable(ObjectIdentifier.FromStrings("catalog", "public", "child"), [])
        {
            PartitionOf = new PgTablePartition(s_parentName, new PgPartitionBounds.DefaultPartition()),
            AccessMethod = parent.AccessMethod,
            Tablespace = parent.Tablespace
        };
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: true, includeServerDefaults: true) with
        {
            ParentTable = parentKind switch
            {
                "matching" => parent,
                "different" => parent with { Name = ObjectIdentifier.FromStrings("catalog", "public", "other") },
                _ => null
            }
        };

        CreateTable statement = partition.ToCreateStatement(true, manager);

        Assert.Equal(accessMethod, statement.PgOptions?.AccessMethod?.Name);
        Assert.Equal(tablespace, statement.PgOptions?.Tablespace?.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexStatement_OmitsOnlyDefaultTablespace(bool unique)
    {
        var index = new PgIndex(new PgIndexDefinition([])
        {
            Unique = unique,
            Tablespace = new Identifier("pg_default")
        })
        {
            Name = new Identifier("index_name")
        };
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: true, includeServerDefaults: true);

        Assert.Null(index.ToCreateStatement(s_parentName, true, manager).PgOptions?.Tablespace);
        Assert.Equal("pg_default", index.ToCreateStatement(s_parentName, true, manager with { PgServerDefaults = null }).PgOptions?.Tablespace?.Name);
        Assert.Equal("pg_default", index.ToCreateStatement(s_parentName, true,
            PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: false, includeServerDefaults: true)).PgOptions?.Tablespace?.Name);
        PgIndex nondefault = index with { Definition = index.Definition with { Tablespace = new Identifier("archive") } };
        Assert.Equal("archive", nondefault.ToCreateStatement(s_parentName, true, manager).PgOptions?.Tablespace?.Name);
    }

    [Fact]
    public void MaterializedViewStatement_OmitsOnlyKnownDefaultStorage()
    {
        var view = new PgMaterializedView(s_parentName, new Select(new SelectBody.SimpleSelectQuery(new SimpleSelect([]))))
        {
            OutputColumns = [],
            AccessMethod = new Identifier("heap"),
            Tablespace = new Identifier("pg_default"),
            WithData = true
        };
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: true, includeServerDefaults: true);

        CreateMaterializedView statement = view.ToCreateStatement(true, manager);
        Assert.Null(statement.AccessMethod);
        Assert.Null(statement.Tablespace);
        Assert.Equal("heap", view.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).AccessMethod?.Name);
        Assert.Equal("pg_default", view.ToCreateStatement(true, manager with { PgServerDefaults = null }).Tablespace?.Name);
        Assert.Equal("heap", view.ToCreateStatement(true,
            PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: false, includeServerDefaults: true)).AccessMethod?.Name);
        PgMaterializedView nondefault = view with { AccessMethod = new Identifier("columnar"), Tablespace = new Identifier("archive") };
        Assert.Equal("columnar", nondefault.ToCreateStatement(true, manager).AccessMethod?.Name);
        Assert.Equal("archive", nondefault.ToCreateStatement(true, manager).Tablespace?.Name);
    }

    [Fact]
    public void Statements_UseConfiguredServerTablespace()
    {
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager(omitModifiersIfDefault: true) with
        {
            PgServerDefaults = GetDefaults(new Identifier("fast"))
        };
        var table = new PgTable(s_parentName, []) { Tablespace = new Identifier("fast") };
        var index = new PgIndex(new PgIndexDefinition([]) { Tablespace = new Identifier("fast") }) { Name = new Identifier("ix") };
        var view = new PgMaterializedView(s_parentName, new Select(new SelectBody.SimpleSelectQuery(new SimpleSelect([]))))
        {
            OutputColumns = [],
            AccessMethod = new Identifier("heap"),
            Tablespace = new Identifier("fast"),
            WithData = true
        };

        Assert.Null(table.ToCreateStatement(true, manager).PgOptions?.Tablespace);
        Assert.Null(index.ToCreateStatement(s_parentName, true, manager).PgOptions?.Tablespace);
        Assert.Null(view.ToCreateStatement(true, manager).Tablespace);
    }

    private static PgServerDefaults GetDefaults(Identifier? tablespace)
    {
        PgServerDefaults defaults = PgTestConfig.GetTestConfig().ServerDefaults;
        return defaults with
        {
            TableAccessMethod = new Identifier("heap"),
            CatalogTablespace = new Identifier("pg_default"),
            Tablespace = tablespace
        };
    }
}
