using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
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
        Assert.Null(partitioned.Tablespace);
        PgTable partition = result.Tables[TableHandle("library_activity", "branch_closure_2026")];
        Assert.Equal("pg_default", partition.Tablespace?.Name);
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

    [Theory]
    [InlineData(21U, "SMALLINT")]
    [InlineData(23U, "INTEGER")]
    [InlineData(20U, "BIGINT")]
    public async Task MapsSequenceIntegerTypes(uint dataTypeId, string expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.SequencesById[AccessionNumberId].DataTypeId = dataTypeId;

        PgSequence sequence = Map(snapshot).Sequences[SequenceHandle("library_catalog", "accession_number")];

        Assert.Equal(PgSequenceDataType.Parse(expected), sequence.DataType);
    }

    [Fact]
    public async Task MapsUnloggedSequence()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[AccessionNumberId].Persistence = 'u';

        PgSequence sequence = Map(snapshot).Sequences[SequenceHandle("library_catalog", "accession_number")];

        Assert.True(sequence.Unlogged);
    }

    [Fact]
    public async Task MapsSequenceOwnedByColumn()
    {
        PgDbSnapshot snapshot = AddAccessionNumberOwner(await GetSnapshotAsync(), BookEditionId, 4);

        PgSequence sequence = Map(snapshot).Sequences[SequenceHandle("library_catalog", "accession_number")];

        Assert.Equal("accession_code", sequence.OwnedBy?.Name);
        Assert.Equal("book_edition", sequence.OwnedBy?.Table?.Name);
    }

    [Fact]
    public async Task MapsSequenceWithoutDependenciesAsUnowned()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Dependencies = [.. rows.Dependencies.Where(dependency =>
                dependency.ObjectClassId != PgSystemTableIds.Relation || dependency.ObjectId != AccessionNumberId)]
        });

        PgSequence sequence = Map(snapshot).Sequences[SequenceHandle("library_catalog", "accession_number")];

        Assert.Null(sequence.OwnedBy);
    }

    [Fact]
    public async Task IgnoresSequenceAutoDependencyOnWholeRelation()
    {
        PgDbSnapshot snapshot = AddAccessionNumberOwner(await GetSnapshotAsync(), BookEditionId, 0);

        PgSequence sequence = Map(snapshot).Sequences[SequenceHandle("library_catalog", "accession_number")];

        Assert.Null(sequence.OwnedBy);
    }

    [Fact]
    public async Task MapsTableStorageAttributes()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        RelationEntity book = snapshot.RelationsById[BookId];
        book.Persistence = 'u';
        book.AccessMethodId = 0;

        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", "book")];

        Assert.True(table.Unlogged);
        Assert.Null(table.AccessMethod);
    }

    [Fact]
    public async Task MapsPartitionedTableWithExplicitTablespace()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[BranchClosureId].TablespaceId = PgDefaultTablespaceId;

        PgTable table = Map(snapshot).Tables[TableHandle("library_activity", "branch_closure")];

        Assert.Equal("pg_default", table.Tablespace?.Name);
    }

    [Fact]
    public async Task MapsExplicitColumnCollationRecordedAsDependency()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        ColumnEntity title = Column(snapshot, BookId, "title");
        uint collationId = snapshot.CollationsById.Values.Single(collation => collation.Name == "catalog_title").CollationId;
        title.CollationId = collationId;
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Dependencies =
            [
                .. rows.Dependencies,
                new DependencyEntity
                {
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectId = BookId,
                    ObjectSubId = title.ColumnNumber,
                    ReferencedObjectClassId = PgSystemTableIds.Collation,
                    ReferencedObjectId = collationId,
                    DependencyKind = 'n'
                }
            ]
        });

        PgColumn column = MapColumn(snapshot, "title");

        Assert.Equal(["library_catalog", "catalog_title"], column.Collation?.Values.Select(value => value.Name));
    }

    [Theory]
    [InlineData('p', "PLAIN")]
    [InlineData('e', "EXTERNAL")]
    [InlineData('x', "EXTENDED")]
    [InlineData('m', "MAIN")]
    public async Task MapsColumnStorageModes(char storageMode, string expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "description").StorageMode = storageMode;

        PgColumn column = MapColumn(snapshot, "description");

        Assert.Equal(PgColumnStorageMode.Parse(expected), column.Storage);
    }

    [Theory]
    [InlineData('\0', "default")]
    [InlineData('p', "pglz")]
    [InlineData('l', "lz4")]
    public async Task MapsColumnCompressionMethods(char compressionMethod, string expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "description").CompressionMethod = compressionMethod;

        PgColumn column = MapColumn(snapshot, "description");

        Assert.Equal(PgCompressionMethod.Parse(expected), column.Compression);
    }

    [Fact]
    public async Task MapsVirtualGeneratedColumn()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "full_title").GenerationKind = 'v';

        PgColumn column = MapColumn(snapshot, "full_title");

        ColumnOption.Generated.AsExpression generated = Assert.IsType<ColumnOption.Generated.AsExpression>(column.Generated);
        Assert.Equal(GenerationMode.Virtual, generated.Mode);
    }

    [Fact]
    public async Task MapsExplicitNotNullConstraintName()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, BookId, "book_title_not_null").Name = "title_required";

        PgColumn column = MapColumn(snapshot, "title");

        ColumnOption.Nullability.NotNull notNull = Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability);
        Assert.Equal("title_required", notNull.Name?.Name);
    }

    [Fact]
    public async Task MapsTableWithoutConstraintRows()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Constraints = [.. rows.Constraints.Where(constraint => constraint.RelationId != BookSearchId)]
        });

        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", "book_search")];

        Assert.Null(table.PrimaryKey);
        Assert.Empty(table.ForeignKeys.Values);
        PgColumn bookId = Assert.Single(table.Columns, column => column.Name.Name == "book_id");
        ColumnOption.Nullability.NotNull notNull = Assert.IsType<ColumnOption.Nullability.NotNull>(bookId.Nullability);
        Assert.Null(notNull.Name);
        Assert.Equal(new PgConstraintOptions(), bookId.NullabilityOptions);
    }

    [Theory]
    [InlineData("custom_book_id_seq", false)]
    [InlineData("book_book_id_seq", true)]
    public async Task MapsAlwaysIdentityWithNonDefaultSequenceName(string sequenceName, bool otherSchema)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "book_id").IdentityKind = 'a';
        RelationEntity sequence = snapshot.RelationsById[BookIdSequenceId];
        sequence.Name = sequenceName;
        if (otherSchema)
        {
            sequence.SchemaId = _fixture.SchemaId("library_identity");
        }

        PgIdentity identity = Assert.IsType<PgIdentity>(MapColumn(snapshot, "book_id").Identity);

        Assert.True(identity.Always);
        Assert.Equal(sequenceName, identity.BackingSequence.Name?.Name);
    }

    [Fact]
    public async Task TruncatesDefaultIdentitySequenceNameToSixtyThreeCharacters()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        string tableName = new('t', 60);
        snapshot.RelationsById[BookId].Name = tableName;
        snapshot.RelationsById[BookIdSequenceId].Name = $"{tableName}_book_id_seq"[..63];

        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", tableName)];

        PgIdentity identity = Assert.IsType<PgIdentity>(
            Assert.Single(table.Columns, column => column.Name.Name == "book_id").Identity);
        Assert.Null(identity.BackingSequence.Name);
    }

    [Fact]
    public async Task MapsNonDefaultIdentityOptions()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        SequenceEntity sequence = snapshot.SequencesById[BookIdSequenceId];
        sequence.StartValue = 5;
        sequence.Increment = 2;
        sequence.MinimumValue = 2;
        sequence.MaximumValue = 100;
        sequence.CacheSize = 10;
        sequence.IsCyclic = true;

        PgIdentity identity = Assert.IsType<PgIdentity>(MapColumn(snapshot, "book_id").Identity);

        Assert.Equal(
            new PgIdentityOptions(5, 2, new PgIdentityOptions.Bound(2), new PgIdentityOptions.Bound(100), 10, true),
            identity.BackingSequence.Options);
    }

    [Theory]
    [InlineData(21U, short.MinValue)]
    [InlineData(23U, int.MinValue)]
    [InlineData(20U, long.MinValue)]
    public async Task OmitsDefaultDescendingIdentityOptionsExceptIncrement(uint dataTypeId, long minimum)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "book_id").DataTypeId = dataTypeId;
        SequenceEntity sequence = snapshot.SequencesById[BookIdSequenceId];
        sequence.Increment = -1;
        sequence.MinimumValue = minimum;
        sequence.MaximumValue = -1;
        sequence.StartValue = -1;

        PgIdentity identity = Assert.IsType<PgIdentity>(MapColumn(snapshot, "book_id").Identity);

        Assert.Equal(new PgIdentityOptions(Increment: -1), identity.BackingSequence.Options);
    }

    [Theory]
    [InlineData("pg_catalog.nextval('library_catalog.accession_number'::regclass)", true)]
    [InlineData("library_catalog.nextval('library_catalog.accession_number'::regclass)", false)]
    [InlineData("pg_catalog.currval('library_catalog.accession_number'::regclass)", false)]
    public async Task BindsOnlyCatalogNextvalDefaults(string definition, bool expectBound)
    {
        PgDbSnapshot snapshot = SetAccessionCodeDefault(await GetSnapshotAsync(), definition);

        PgColumn column = MapEditionAccessionCode(snapshot, _config);

        Assert.Equal(expectBound, column.DefaultSequence != null);
    }

    [Fact]
    public async Task DoesNotBindUnqualifiedNextvalWhenSearchPathDoesNotStartWithCatalog()
    {
        PgDbSnapshot snapshot = SetAccessionCodeDefault(
            await GetSnapshotAsync(), "nextval('library_catalog.accession_number'::regclass)");
        PgConfig config = PgTestConfig.GetTestConfig(
            [new Identifier("public", QuoteStyle.None), new Identifier("pg_catalog", QuoteStyle.None)]);

        PgColumn column = MapEditionAccessionCode(snapshot, config);

        Assert.Null(column.DefaultSequence);
    }

    [Fact]
    public async Task DoesNotBindNextvalDefaultWithoutColumnExpressionRow()
    {
        PgDbSnapshot snapshot = SetAccessionCodeDefault(
            await GetSnapshotAsync(), "nextval('library_catalog.accession_number'::regclass)");
        uint defaultId = AccessionCodeDefaultId(snapshot);
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            ColumnExpressions = [.. rows.ColumnExpressions.Where(row => row.ExpressionId != defaultId)]
        });

        Assert.Null(MapEditionAccessionCode(snapshot, _config).DefaultSequence);
    }

    [Fact]
    public async Task DoesNotBindNextvalDefaultWithoutDefaultDependencies()
    {
        PgDbSnapshot snapshot = SetAccessionCodeDefault(
            await GetSnapshotAsync(), "nextval('library_catalog.accession_number'::regclass)");
        uint defaultId = AccessionCodeDefaultId(snapshot);
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Dependencies = [.. rows.Dependencies.Where(row =>
                row.ObjectClassId != PgSystemTableIds.AttributeDefault || row.ObjectId != defaultId)]
        });

        Assert.Null(MapEditionAccessionCode(snapshot, _config).DefaultSequence);
    }

    [Fact]
    public async Task DoesNotBindNextvalDefaultWithoutSequenceDependency()
    {
        PgDbSnapshot snapshot = SetAccessionCodeDefault(
            await GetSnapshotAsync(), "nextval('library_catalog.accession_number'::regclass)");
        foreach (DependencyEntity dependency in snapshot.DependenciesByObject[
            (PgSystemTableIds.AttributeDefault, AccessionCodeDefaultId(snapshot), 0)])
        {
            dependency.ReferencedObjectId = BookId;
        }

        Assert.Null(MapEditionAccessionCode(snapshot, _config).DefaultSequence);
    }

    [Fact]
    public async Task SkipsNonLocalConstraintsAndMapsUniqueNullsNotDistinct()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.IndexesById[Constraint(snapshot, ContributorId, "uc_contributor").IndexId].NullsNotDistinct = true;

        PgTable mapped = Map(snapshot).Tables[TableHandle("library_catalog", "contributor")];
        Constraint(snapshot, ContributorId, "uc_contributor").IsLocal = false;
        PgTable withoutLocal = Map(snapshot).Tables[TableHandle("library_catalog", "contributor")];

        Assert.False(Assert.Single(mapped.UniqueConstraints.Values).NullsDistinct);
        Assert.Empty(withoutLocal.UniqueConstraints.Values);
    }

    [Theory]
    [InlineData("EXCLUDE USING btree (first_name WITH =)")]
    [InlineData("EXCLUDE (first_name WITH =)")]
    public async Task MapsExclusionConstraint(string definition)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        ConstraintEntity constraint = Constraint(snapshot, ContributorId, "uc_contributor");
        constraint.ConstraintKind = 'x';
        constraint.IsDeferrable = true;
        snapshot.IndexesById[constraint.IndexId].IsExclusionConstraint = true;
        snapshot.DeparsedObjectsByObject[(PgSystemTableIds.Constraint, constraint.ConstraintId)].Definition = definition;

        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", "contributor")];

        PgTableConstraint.Exclusion exclusion = Assert.Single(table.Exclusions.Values);
        Assert.Equal("uc_contributor", exclusion.Name.Name);
        Assert.Equal(IndexMethod.Default, exclusion.Method);
        Assert.True(exclusion.Options.Deferrable);
        Assert.Empty(table.UniqueConstraints.Values);
    }

    [Fact]
    public async Task MapsCheckConstraintNoInherit()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        SiteUserCheck(snapshot).NoInherit = true;

        PgTable table = Map(snapshot).Tables[TableHandle("library_identity", "site_user")];

        Assert.True(Assert.Single(table.Checks.Values).Options.NoInherit);
    }

    [Fact]
    public async Task MapsPrimaryKeyWithoutBackingIndex()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, BookId, "book_pkey").IndexId = 0;

        PgPrimaryKey primaryKey = Assert.IsType<PgPrimaryKey>(
            Map(snapshot).Tables[TableHandle("library_catalog", "book")].PrimaryKey);

        Assert.Null(primaryKey.IncludedColumns);
        Assert.Equal(new PgBackingIndex(), primaryKey.BackingIndex);
    }

    [Fact]
    public async Task MapsPrimaryKeyBackingIndexWithDifferentName()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[Constraint(snapshot, BookId, "book_pkey").IndexId].Name = "book_primary";

        PgPrimaryKey primaryKey = Assert.IsType<PgPrimaryKey>(
            Map(snapshot).Tables[TableHandle("library_catalog", "book")].PrimaryKey);

        Assert.Equal("book_primary", primaryKey.BackingIndex.Name?.Name);
        Assert.True(primaryKey.BackingIndex.AdoptionHasExplicitConstraintName);
    }

    [Theory]
    [InlineData(new short[] { 1, 2 }, "title")]
    [InlineData(new short[] { 1, 0 }, null)]
    public async Task MapsPrimaryKeyIncludedColumns(short[] columnNumbers, string? expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.IndexesById[Constraint(snapshot, BookId, "book_pkey").IndexId].ColumnNumbers = columnNumbers;

        PgPrimaryKey primaryKey = Assert.IsType<PgPrimaryKey>(
            Map(snapshot).Tables[TableHandle("library_catalog", "book")].PrimaryKey);

        Assert.Equal(expected, primaryKey.IncludedColumns?.Columns.Single().Name);
    }

    [Theory]
    [InlineData(' ', "NO ACTION")]
    [InlineData('a', "NO ACTION")]
    [InlineData('r', "RESTRICT")]
    [InlineData('c', "CASCADE")]
    [InlineData('n', "SET NULL")]
    [InlineData('d', "SET DEFAULT")]
    public async Task MapsForeignKeyReferentialActions(char action, string expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        ConstraintEntity constraint = Constraint(snapshot, BookEditionId, "book_edition_book_id_fkey");
        constraint.DeleteAction = action;
        constraint.UpdateAction = action;
        constraint.MatchKind = ' ';

        PgTableConstraint.ForeignKey foreignKey = Assert.Single(
            Map(snapshot).Tables[TableHandle("library_catalog", "book_edition")].ForeignKeys.Values);

        Assert.Equal(ReferentialAction.Parse(expected), foreignKey.OnDelete);
        Assert.Equal(ReferentialAction.Parse(expected), foreignKey.OnUpdate);
    }

    [Theory]
    [InlineData('d', "DELETE", false)]
    [InlineData('*', "ALL", true)]
    [InlineData('w', "UPDATE", true)]
    [InlineData('r', "SELECT", false)]
    public async Task DerivesPolicyWithCheckFromUsingOnlyForAllAndUpdate(char command, string expected, bool inheritsUsing)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        PolicyEntity policy = StaffReadPolicy(snapshot);
        policy.Command = command;
        policy.RoleIds = [policy.RoleIds[0], policy.RoleIds[0]];

        PgPolicy mapped = Map(snapshot).Tables[TableHandle("library_identity", "site_user")]
            .Policies[new Identifier("site_user_staff_read", QuoteStyle.None)];

        Assert.Equal(PgPolicyCommand.Parse(expected), mapped.Command);
        Assert.Equal(inheritsUsing ? mapped.NormalizedUsing : null, mapped.NormalizedWithCheck);
        Assert.Single(mapped.Roles);
    }

    [Theory]
    [InlineData("DEFAULT", typeof(PgPartitionBounds.DefaultPartition))]
    [InlineData("FOR VALUES IN ('2026-01-01')", typeof(PgPartitionBounds.List))]
    [InlineData("FOR VALUES WITH (modulus 4, remainder 1)", typeof(PgPartitionBounds.Hash))]
    [InlineData("FOR VALUES FROM (MINVALUE) TO (MAXVALUE)", typeof(PgPartitionBounds.Range))]
    public async Task MapsPartitionBoundKinds(string partitionBound, Type expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.DeparsedRelationsByRelationId[BranchClosure2026Id].PartitionBound = partitionBound;

        PgTablePartition partition = Assert.IsType<PgTablePartition>(
            Map(snapshot).Tables[TableHandle("library_activity", "branch_closure_2026")].PartitionOf);

        Assert.IsType(expected, partition.Bound);
    }

    [Fact]
    public async Task MapsUnboundedRangePartitionValues()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.DeparsedRelationsByRelationId[BranchClosure2026Id].PartitionBound =
            "FOR VALUES FROM (MINVALUE) TO (MAXVALUE)";

        PgPartitionBounds.Range range = Assert.IsType<PgPartitionBounds.Range>(
            Map(snapshot).Tables[TableHandle("library_activity", "branch_closure_2026")].PartitionOf?.Bound);

        Assert.IsType<PgPartitionBounds.RangeValue.MinValue>(Assert.Single(range.From));
        Assert.IsType<PgPartitionBounds.RangeValue.MaxValue>(Assert.Single(range.To));
    }

    [Theory]
    [InlineData('d', null)]
    [InlineData('n', "NOTHING")]
    [InlineData('f', "FULL")]
    public async Task MapsReplicaIdentityModes(char replicaIdentity, string? expected)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[BookId].ReplicaIdentity = replicaIdentity;

        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", "book")];

        Assert.Equal(
            expected == null ? null : new PgReplicaIdentity.Mode(PgReplicaIdentityMode.Parse(expected)),
            table.ReplicaIdentity);
    }

    [Fact]
    public async Task MapsReplicaIdentityUsingIndex()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[BookId].ReplicaIdentity = 'i';
        snapshot.IndexesById[Constraint(snapshot, BookId, "book_pkey").IndexId].IsReplicaIdentity = true;

        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", "book")];

        PgReplicaIdentity.UsingIndex usingIndex = Assert.IsType<PgReplicaIdentity.UsingIndex>(table.ReplicaIdentity);
        Assert.Equal("book_pkey", usingIndex.Index.Name);
    }

    [Fact]
    public async Task RejectsSequenceWithoutSequenceRow()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Sequences = [.. rows.Sequences.Where(sequence => sequence.SequenceId != AccessionNumberId)]
        });

        AssertMapFails<InvalidOperationException>(snapshot, "has no pg_sequence row");
    }

    [Fact]
    public async Task RejectsSequenceWithUnsupportedDataType()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.SequencesById[AccessionNumberId].DataTypeId = 25;

        AssertMapFails<InvalidOperationException>(snapshot, "unsupported data type");
    }

    [Theory]
    [InlineData(false, 4, "missing owner relation")]
    [InlineData(true, 99, "missing owner column")]
    public async Task RejectsSequenceOwnerThatIsAbsent(bool relationExists, int columnNumber, string message)
    {
        PgDbSnapshot snapshot = AddAccessionNumberOwner(
            await GetSnapshotAsync(), relationExists ? BookEditionId : MissingObjectId, columnNumber);

        AssertMapFails<InvalidOperationException>(snapshot, message);
    }

    [Fact]
    public async Task RejectsTableWithoutColumnRows()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Columns = [.. rows.Columns.Where(column => column.RelationId != BookSearchId)]
        });

        AssertMapFails<InvalidOperationException>(snapshot, "has no attribute rows");
    }

    [Theory]
    [InlineData('z', '\0', "column storage mode")]
    [InlineData('x', 'z', "compression method")]
    public async Task RejectsUnsupportedColumnStorage(char storageMode, char compressionMethod, string message)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        ColumnEntity column = Column(snapshot, BookId, "description");
        column.StorageMode = storageMode;
        column.CompressionMethod = compressionMethod;

        AssertMapFails<InvalidOperationException>(snapshot, message);
    }

    [Fact]
    public async Task RejectsColumnWithoutDeparsedColumnRow()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Deparsed = rows.Deparsed with
            {
                Columns = [.. rows.Deparsed.Columns.Where(column => column.RelationId != BookId || column.ColumnNumber != 4)]
            }
        });

        AssertMapFails<InvalidOperationException>(snapshot, "has no deparsed column row");
    }

    [Fact]
    public async Task RejectsGeneratedColumnWithoutExpression()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        short columnNumber = Column(snapshot, BookId, "full_title").ColumnNumber;
        snapshot.DeparsedColumnsByRelationIdAndColumnNumber[(BookId, columnNumber)].DefaultDefinition = null;

        AssertMapFails<InvalidOperationException>(snapshot, "has no deparsed expression");
    }

    [Fact]
    public async Task RejectsUnsupportedIdentityKind()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "book_id").IdentityKind = 'z';

        AssertMapFails<InvalidOperationException>(snapshot, "Unsupported PostgreSQL identity kind");
    }

    [Fact]
    public async Task RejectsIdentityWithoutInternalSequence()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        foreach (DependencyEntity dependency in snapshot.DependenciesByObject[(PgSystemTableIds.Relation, BookIdSequenceId, 0)])
        {
            if (dependency.DependencyKind == 'i')
            {
                dependency.DependencyKind = 'n';
            }
        }

        AssertMapFails<InvalidOperationException>(snapshot, "has no internally linked sequence");
    }

    [Fact]
    public async Task RejectsIdentityColumnWithNonIntegerType()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Column(snapshot, BookId, "book_id").DataTypeId = 25;

        AssertMapFails<InvalidOperationException>(snapshot, "Unsupported identity column type");
    }

    [Fact]
    public async Task RejectsUnvalidatedConstraint()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, ContributorId, "uc_contributor").IsValidated = false;

        AssertMapFails<NotSupportedException>(snapshot, "Unvalidated constraint");
    }

    [Fact]
    public async Task RejectsUnsupportedConstraintKind()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, ContributorId, "uc_contributor").ConstraintKind = 't';

        AssertMapFails<NotSupportedException>(snapshot, "Unsupported PostgreSQL constraint kind");
    }

    [Fact]
    public async Task RejectsTableWithMultiplePrimaryKeys()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, ContributorId, "uc_contributor").ConstraintKind = 'p';

        AssertMapFails<InvalidOperationException>(snapshot, "more than one primary key");
    }

    [Fact]
    public async Task RejectsForeignKeyWithMatchFull()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, BookEditionId, "book_edition_book_id_fkey").MatchKind = 'f';

        AssertMapFails<NotSupportedException>(snapshot, "unsupported MATCH mode");
    }

    [Fact]
    public async Task RejectsForeignKeyWithMissingReferencedRelation()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, BookEditionId, "book_edition_book_id_fkey").ReferencedRelationId = MissingObjectId;

        AssertMapFails<InvalidOperationException>(snapshot, "refers to missing relation");
    }

    [Fact]
    public async Task RejectsUnsupportedReferentialAction()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, BookEditionId, "book_edition_book_id_fkey").DeleteAction = 'z';

        AssertMapFails<InvalidOperationException>(snapshot, "Unsupported PostgreSQL referential action");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectsConstraintWithoutColumns(bool columnNumbersNull)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, ContributorId, "uc_contributor").ColumnNumbers = columnNumbersNull ? null : [];

        AssertMapFails<InvalidOperationException>(snapshot, "has no recorded columns");
    }

    [Fact]
    public async Task RejectsConstraintWithMissingBackingIndexRow()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Constraint(snapshot, ContributorId, "uc_contributor").IndexId = MissingObjectId;

        AssertMapFails<InvalidOperationException>(snapshot, "refers to missing index OID");
    }

    [Fact]
    public async Task RejectsConstraintWithMissingBackingIndexRelation()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        uint indexId = Constraint(snapshot, ContributorId, "uc_contributor").IndexId;
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Relations = [.. rows.Relations.Where(relation => relation.RelationId != indexId)]
        });

        AssertMapFails<InvalidOperationException>(snapshot, "refers to missing backing index OID");
    }

    [Fact]
    public async Task RejectsConstraintWithoutDeparsedDefinition()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        uint constraintId = SiteUserCheck(snapshot).ConstraintId;
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Deparsed = rows.Deparsed with
            {
                Objects = [.. rows.Deparsed.Objects.Where(row =>
                    row.ClassId != PgSystemTableIds.Constraint || row.ObjectId != constraintId)]
            }
        });

        AssertMapFails<InvalidOperationException>(snapshot, "has no deparsed definition");
    }

    [Fact]
    public async Task RejectsUnsupportedPolicyCommand()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        StaffReadPolicy(snapshot).Command = 'z';

        AssertMapFails<InvalidOperationException>(snapshot, "Unsupported PostgreSQL policy command");
    }

    [Fact]
    public async Task RejectsPartitionWithoutTableParent()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        Assert.Single(snapshot.RelationInheritancesByRelationId[BranchClosure2026Id]).ParentRelationId = AccessionNumberId;

        AssertMapFails<InvalidOperationException>(snapshot, "has no table parent dependency");
    }

    [Theory]
    [InlineData('i', "has no replica identity index")]
    [InlineData('z', "Unsupported PostgreSQL replica identity")]
    public async Task RejectsUnresolvableReplicaIdentity(char replicaIdentity, string message)
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[BookId].ReplicaIdentity = replicaIdentity;

        AssertMapFails<InvalidOperationException>(snapshot, message);
    }

    [Fact]
    public async Task RejectsTableWithAccessMethodAbsentFromSnapshot()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync();
        snapshot.RelationsById[BookId].AccessMethodId = MissingObjectId;

        AssertMapFails<InvalidOperationException>(snapshot, $"Referenced access method OID {MissingObjectId} is absent from the snapshot.");
    }

    private const uint MissingObjectId = 1;
    private const uint PgDefaultTablespaceId = 1663;

    private uint BookId => RelationId("library_catalog", "book");
    private uint BookEditionId => RelationId("library_catalog", "book_edition");
    private uint BookSearchId => RelationId("library_catalog", "book_search");
    private uint ContributorId => RelationId("library_catalog", "contributor");
    private uint AccessionNumberId => RelationId("library_catalog", "accession_number");
    private uint BookIdSequenceId => RelationId("library_catalog", "book_book_id_seq");
    private uint BranchClosureId => RelationId("library_activity", "branch_closure");
    private uint BranchClosure2026Id => RelationId("library_activity", "branch_closure_2026");

    private async Task<PgDbSnapshot> GetSnapshotAsync()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        return snapshot;
    }

    private PgTableMappingResult Map(PgDbSnapshot snapshot, PgConfig? config = null)
    {
        return new PgTableMapper(config ?? _config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();
    }

    private PgColumn MapColumn(PgDbSnapshot snapshot, string columnName)
    {
        PgTable table = Map(snapshot).Tables[TableHandle("library_catalog", "book")];
        return Assert.Single(table.Columns, column => column.Name.Name == columnName);
    }

    private PgColumn MapEditionAccessionCode(PgDbSnapshot snapshot, PgConfig config)
    {
        PgTable table = Map(snapshot, config).Tables[TableHandle("library_catalog", "book_edition")];
        return Assert.Single(table.Columns, column => column.Name.Name == "accession_code");
    }

    private void AssertMapFails<TException>(PgDbSnapshot snapshot, string message)
        where TException : Exception
    {
        TException exception = Assert.Throws<TException>(() => Map(snapshot));
        Assert.Contains(message, exception.Message);
    }

    private uint RelationId(string schema, string name)
    {
        return _fixture.ObjectId(PgSystemTableIds.Relation, schema, name);
    }

    private static ColumnEntity Column(PgDbSnapshot snapshot, uint relationId, string name)
    {
        return Assert.Single(snapshot.ColumnsByRelationId[relationId], column => column.Name == name);
    }

    private static ConstraintEntity Constraint(PgDbSnapshot snapshot, uint relationId, string name)
    {
        return Assert.Single(snapshot.ConstraintsByRelationId[relationId], constraint => constraint.Name == name);
    }

    private ConstraintEntity SiteUserCheck(PgDbSnapshot snapshot)
    {
        return Constraint(
            snapshot, RelationId("library_identity", "site_user"), "chk_site_user_one_of_patron_or_employee");
    }

    private PolicyEntity StaffReadPolicy(PgDbSnapshot snapshot)
    {
        return Assert.Single(
            snapshot.PoliciesByRelationId[RelationId("library_identity", "site_user")],
            policy => policy.Name == "site_user_staff_read");
    }

    private uint AccessionCodeDefaultId(PgDbSnapshot snapshot)
    {
        short columnNumber = Column(snapshot, BookEditionId, "accession_code").ColumnNumber;
        return Assert.Single(
            snapshot.ColumnExpressionsByRelationId[BookEditionId],
            expression => expression.ColumnNumber == columnNumber).ExpressionId;
    }

    private PgDbSnapshot SetAccessionCodeDefault(PgDbSnapshot snapshot, string definition)
    {
        short columnNumber = Column(snapshot, BookEditionId, "accession_code").ColumnNumber;
        snapshot.DeparsedColumnsByRelationIdAndColumnNumber[(BookEditionId, columnNumber)].DefaultDefinition = definition;
        return snapshot;
    }

    private PgDbSnapshot AddAccessionNumberOwner(PgDbSnapshot snapshot, uint relationId, int columnNumber)
    {
        PgDbRows rows = snapshot.ToRows();
        return new PgDbSnapshot(rows with
        {
            Dependencies =
            [
                .. rows.Dependencies,
                new DependencyEntity
                {
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectId = AccessionNumberId,
                    ReferencedObjectClassId = PgSystemTableIds.Relation,
                    ReferencedObjectId = relationId,
                    ReferencedObjectSubId = columnNumber,
                    DependencyKind = 'a'
                }
            ]
        });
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
