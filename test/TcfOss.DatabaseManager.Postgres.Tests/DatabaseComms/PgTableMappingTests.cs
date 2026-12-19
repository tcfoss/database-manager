using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgTableMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsColumnsConstraintsSequencesAndPartitions()
    {
        PgTableMappingResult result = await MapAsync();

        PgTable book = result.Tables[TableHandle("library_catalog", "book")];
        PgColumn title = Assert.Single(book.Columns, column => column.Name.Name == "title");
        Assert.IsType<PgDataType.PgVarchar>(title.DataType);
        Assert.IsType<ColumnOption.Nullability.NotNull>(title.Nullability);
        Assert.NotNull(title.Collation);
        PgColumn id = Assert.Single(book.Columns, column => column.Name.Name == "book_id");
        PgIdentity identity = Assert.IsType<PgIdentity>(id.Identity);
        Assert.False(identity.Always);
        Assert.Null(identity.BackingSequence.Name);
        Assert.NotNull(Assert.Single(book.Columns, column => column.Name.Name == "full_title").Generated);

        PgPrimaryKey primaryKey = Assert.IsType<PgPrimaryKey>(book.PrimaryKey);
        Assert.Equal("book_id", Assert.Single(primaryKey.Columns).Name);

        PgTable edition = result.Tables[TableHandle("library_catalog", "book_edition")];
        Assert.Contains(edition.ForeignKeys.Values, key => key.Name.Name == "book_edition_book_id_fkey");
        Assert.Equal("book_edition_pkey", edition.PrimaryKey?.Name.Name);
        PgColumn accessionCode = Assert.Single(edition.Columns, column => column.Name.Name == "accession_code");
        Assert.IsType<ColumnOption.ColumnDefault.DefaultExpression>(accessionCode.Default);

        PgTable siteUser = result.Tables[TableHandle("library_identity", "site_user")];
        Assert.Contains(siteUser.Checks.Values, check => check.Name.Name == "chk_site_user_one_of_patron_or_employee");

        PgTable partitioned = result.Tables[TableHandle("library_activity", "branch_closure")];
        Assert.NotNull(partitioned.PartitionBy);
        PgTable partition = result.Tables[TableHandle("library_activity", "branch_closure_2026")];
        Assert.Equal(partitioned.Name, partition.PartitionOf?.Parent);
        Assert.IsType<PgPartitionBounds.Range>(partition.PartitionOf?.Bound);
        PgInheritedConstraint inheritedPrimary = Assert.Single(partition.InheritedConstraints);
        Assert.True(inheritedPrimary.IsPrimary);
        Assert.Equal("branch_closure_pkey", inheritedPrimary.ParentName?.Name);
        PgInheritedIndex.Generated inheritedIndex = Assert.IsType<PgInheritedIndex.Generated>(
            Assert.Single(partition.InheritedIndexes));
        Assert.Equal("branch_closure_pkey", inheritedIndex.ParentIndexName?.Name);

        PgSequence sequence = result.Sequences[SequenceHandle("library_catalog", "accession_number")];
        Assert.Equal(1000, sequence.Start);
        Assert.Null(sequence.OwnedBy);
        Assert.Single(result.Sequences);
    }

    [Fact]
    public async Task BindsDirectNextvalDefaultsToTheirSequences()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book_edition");
        short columnNumber = snapshot.ColumnsByRelationId[relationId]
            .Single(column => column.Name == "accession_code")
            .ColumnNumber;
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Deparsed = rows.Deparsed with
            {
                Columns = rows.Deparsed.Columns.Select(column =>
                    column.RelationId == relationId && column.ColumnNumber == columnNumber
                        ? column with { DefaultDefinition = "nextval('library_catalog.accession_number'::regclass)" }
                        : column).ToArray()
            }
        });
        PgObjectScope scope = PgContextFixture.CreateLibraryScope(snapshot);

        PgTable table = new PgTableMapper(_config, snapshot, scope).Map()
            .Tables[TableHandle("library_catalog", "book_edition")];

        PgColumn accessionCode = Assert.Single(table.Columns, column => column.Name.Name == "accession_code");
        Assert.Equal("accession_number", accessionCode.DefaultSequence?.Name);
    }

    [Fact]
    public async Task MapsStandaloneIndexesAndBindsConstraintIndexes()
    {
        PgTableMappingResult result = await MapAsync();

        PgTable edition = result.Tables[TableHandle("library_catalog", "book_edition")];
        PgIndex partial = Assert.Single(edition.Indexes.Values);
        Assert.Equal("idx_active_edition_accession", partial.Name.Name);
        Assert.True(partial.Definition.Unique);
        Assert.NotNull(partial.Definition.Predicate);
        Assert.Empty(edition.UniqueConstraints.Values);
        Assert.Null(edition.PrimaryKey?.BackingIndex.Name);

        PgTable contributor = result.Tables[TableHandle("library_catalog", "contributor")];
        Assert.Equal(
            "idx_contributor_sortable_name",
            Assert.Single(contributor.Indexes.Values).Name.Name);
        Assert.Equal("contributor_pkey", contributor.PrimaryKey?.Name.Name);

        PgTable search = result.Tables[TableHandle("library_catalog", "book_search")];
        PgIndex gin = Assert.Single(search.Indexes.Values);
        Assert.IsType<IndexMethod.BuiltIn>(gin.Definition.Method);
        Assert.Equal(BuiltInIndexMethod.Gin, Assert.IsType<IndexMethod.BuiltIn>(gin.Definition.Method).Method);
        Assert.IsType<PgKeyPart.IndexExpression>(Assert.Single(gin.Definition.Columns));
    }

    [Fact]
    public async Task SelfReferencingForeignKeyDoesNotOwnItsReferencedUniqueIndex()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint tableId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book_edition");
        uint indexId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "idx_active_edition_accession");
        ConstraintEntity foreignKey = Assert.Single(snapshot.ConstraintsByRelationId[tableId], row => row.ConstraintKind == 'f');
        foreignKey.IndexId = indexId;
        foreignKey.ReferencedRelationId = tableId;
        foreignKey.ColumnNumbers = snapshot.IndexesById[indexId].ColumnNumbers;
        foreignKey.ReferencedColumnNumbers = foreignKey.ColumnNumbers;
        snapshot.DeparsedRelationsByRelationId[indexId].IndexDefinition =
            "CREATE UNIQUE INDEX idx_active_edition_accession ON library_catalog.book_edition (accession_code)";

        PgTable table = new PgTableMapper(_config, snapshot, scope).Map()
            .Tables[TableHandle("library_catalog", "book_edition")];

        Assert.Equal(table.Name, Assert.Single(table.ForeignKeys.Values).ReferencedTable);
        Assert.Equal("idx_active_edition_accession", Assert.Single(table.Indexes.Values).Name.Name);
    }

    [Fact]
    public async Task MapsOwnersAndRowSecurity()
    {
        PgTableMappingResult result = await MapAsync();
        var admin = new Identifier("admin", QuoteStyle.None);
        var librarian = new Identifier("librarian", QuoteStyle.None);

        Assert.Equal(librarian, result.Tables[TableHandle("library_identity", "employee")].Owner);
        Assert.Equal(admin, result.Tables[TableHandle("library_catalog", "book")].Owner);
        Assert.Equal(librarian, result.Sequences[SequenceHandle("library_catalog", "accession_number")].Owner);

        PgTable book = result.Tables[TableHandle("library_catalog", "book")];
        Assert.Null(book.RowSecurityEnabled);
        Assert.Null(book.RowSecurityForced);
        Assert.Empty(book.Policies);
        PgTable patron = result.Tables[TableHandle("library_identity", "patron")];
        Assert.True(patron.RowSecurityEnabled);
        Assert.Null(patron.RowSecurityForced);
        PgTable siteUser = result.Tables[TableHandle("library_identity", "site_user")];
        Assert.True(siteUser.RowSecurityEnabled);
        Assert.True(siteUser.RowSecurityForced);
    }

    [Fact]
    public async Task MapsPoliciesEquivalentToTheirSourceDeclarations()
    {
        PgTableMappingResult result = await MapAsync();
        DatabaseComponentDict<PgPolicy> source = BuildSourcePolicies("""
            CREATE TABLE library_identity.site_user
            (
                employee_id integer,
                email varchar(100) NOT NULL,
                is_active boolean NOT NULL,
                registration_date timestamp NOT NULL
            );
            CREATE POLICY site_user_staff_read ON library_identity.site_user
                FOR SELECT
                TO librarian
                USING (is_active);
            CREATE POLICY site_user_employee_only ON library_identity.site_user
                AS RESTRICTIVE
                FOR UPDATE
                USING (employee_id IS NOT NULL)
                WITH CHECK (email <> '' AND employee_id IS NOT NULL);
            CREATE POLICY site_user_registration ON library_identity.site_user
                FOR INSERT
                TO librarian, admin
                WITH CHECK (registration_date <= CURRENT_TIMESTAMP);
            """);

        DatabaseComponentDict<PgPolicy> loaded = result.Tables[TableHandle("library_identity", "site_user")].Policies;

        Assert.Equal(3, source.Count);
        Assert.Equal(source.Count, loaded.Count);
        Identifier[] exactlyComparable =
        [
            new("site_user_staff_read", QuoteStyle.None),
            new("site_user_registration", QuoteStyle.None)
        ];
        foreach (Identifier name in exactlyComparable)
        {
            Assert.Equal(source[name], loaded[name]);
        }
        // PostgreSQL stores WITH CHECK as ((email)::text <> ''::text); dropping the implicit column cast needs
        // column-type-aware reconciliation, which is deferred to Milestone 4.
        var employeeOnly = new Identifier("site_user_employee_only", QuoteStyle.None);
        Assert.Equal(source[employeeOnly].NormalizedUsing, loaded[employeeOnly].NormalizedUsing);
        Assert.NotNull(loaded[employeeOnly].WithCheck);
        PgPolicy registration = loaded[new Identifier("site_user_registration", QuoteStyle.None)];
        Assert.Equal(PgPolicyCommand.Insert, registration.Command);
        Assert.False(registration.Restrictive);
        Assert.Equal(["admin", "librarian"], registration.Roles.Select(role => Assert.IsType<Account.Identity>(role).Name.Name));
        Assert.Null(registration.Using);
        Assert.True(loaded[new Identifier("site_user_employee_only", QuoteStyle.None)].Restrictive);
    }

    private async Task<PgTableMappingResult> MapAsync()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        return new PgTableMapper(_config, snapshot, scope).Map();
    }

    private ObjectHandle TableHandle(string schema, string name)
    {
        return ObjectHandle.Create(Name(schema, name), _config.NameHandling);
    }

    private ObjectHandle SequenceHandle(string schema, string name)
    {
        return ObjectHandle.Create(Name(schema, name), _config.NameHandling);
    }

    private DatabaseComponentDict<PgPolicy> BuildSourcePolicies(string sql)
    {
        var parser = new PgParser();
        var state = new ParserState(parser.Grammar, [.. new PgLexer().Tokenize(sql)]);
        var builder = new PgDefinitionBuilder(_config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(parser.Parse(state, null), new SchemaIdentifier("public", new CatalogIdentifier(_config.CatalogName)), 0);
        return builder.ToDefinition().Tables[TableHandle("library_identity", "site_user")].Policies;
    }

    private ObjectIdentifier Name(string schema, string name)
    {
        return ObjectIdentifier.FromStrings(_config.CatalogName, schema, name, _config.QuoteStyle);
    }
}
