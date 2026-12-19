using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class DeparsedTextTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private const uint ConstraintClassId = 2606;
    private const uint TriggerClassId = 2620;
    private const uint RoutineClassId = 1255;

    private readonly PgContext _context = fixture.Context;
    private readonly DeparsedColumnEntity[] _columns = PostgresContextTestData.GetDeparsedColumnEntities();
    private readonly DeparsedRelationEntity[] _relations = PostgresContextTestData.GetDeparsedRelationEntities();
    private readonly DeparsedDomainEntity[] _domains = PostgresContextTestData.GetDeparsedDomainEntities();
    private readonly DeparsedObjectEntity[] _objects = PostgresContextTestData.GetDeparsedObjectEntities();

    [Fact]
    public void ColumnRowsMatchColumnsAndDefaults()
    {
        var defaults = _context.ColumnExpressions.ToList();
        var columns = _context.Columns.ToList();

        Assert.All(_columns, row => Assert.Single(columns,
            column => column.RelationId == row.RelationId && column.ColumnNumber == row.ColumnNumber));
        Assert.All(defaults, expression => Assert.Single(_columns,
            row => row.RelationId == expression.RelationId && row.ColumnNumber == expression.ColumnNumber
                && row.DefaultDefinition != null));
    }

    [Fact]
    public void RelationRowsHaveTheDefinitionsForTheirKind()
    {
        var relations = _context.Relations.ToDictionary(relation => relation.RelationId);

        Assert.All(_relations, row =>
        {
            char kind = relations[row.RelationId].RelationKind;
            Assert.Equal(kind is 'i' or 'I', row.IndexDefinition != null);
            Assert.Equal(kind is 'v' or 'm', row.ViewQuery != null);
            Assert.Equal(kind == 'p', row.PartitionKey != null);
        });
        Assert.Contains(_relations, row => row.PartitionBound != null);
    }

    [Fact]
    public void DomainRowsMatchDomains()
    {
        var domainIds = _context.DataTypes
            .Where(type => type.TypeKind == 'd')
            .Select(type => type.DataTypeId)
            .ToHashSet();

        Assert.Equal(domainIds, [.. _domains.Select(row => row.TypeId)]);
    }

    [Fact]
    public void ObjectRowsJoinToTheirCatalogs()
    {
        var constraintIds = _context.Constraints.Select(constraint => constraint.ConstraintId).ToHashSet();
        var triggerIds = _context.Triggers.Select(trigger => trigger.TriggerId).ToHashSet();
        var routineIds = _context.Routines.Select(routine => routine.RoutineId).ToHashSet();

        Assert.All(ObjectsOf(ConstraintClassId), row => Assert.Contains(row.ObjectId, constraintIds));
        Assert.All(ObjectsOf(TriggerClassId), row => Assert.Contains(row.ObjectId, triggerIds));
        Assert.All(ObjectsOf(RoutineClassId), row => Assert.Contains(row.ObjectId, routineIds));
        Assert.DoesNotContain(_objects, row => row.ClassId is not (ConstraintClassId or TriggerClassId or RoutineClassId));
    }

    [Fact]
    public void DefinitionsQualifyNamesOutsidePgCatalog()
    {
        var edition = Assert.Single(_context.Relations.Where(relation => relation.Name == "book_edition"));
        var index = Assert.Single(_context.Relations.Where(relation => relation.Name == "idx_active_edition_accession"));

        Assert.Contains(_columns, row => row.RelationId == edition.RelationId
            && row.DefaultDefinition?.Contains("'library_catalog.accession_number'::regclass", StringComparison.Ordinal) == true);
        var indexRow = Assert.Single(_relations, row => row.RelationId == index.RelationId);
        Assert.Contains("ON library_catalog.book_edition USING btree", indexRow.IndexDefinition, StringComparison.Ordinal);
    }

    [Fact]
    public void ImplicitAndExtensionRoutinesAreSkipped()
    {
        var routineIds = _context.Routines
            .Where(routine => routine.Name == "closure_period" || routine.Name == "similarity")
            .Select(routine => routine.RoutineId)
            .ToHashSet();

        Assert.NotEmpty(routineIds);
        Assert.DoesNotContain(ObjectsOf(RoutineClassId), row => routineIds.Contains(row.ObjectId));
    }

    private IEnumerable<DeparsedObjectEntity> ObjectsOf(uint classId)
    {
        IEnumerable<DeparsedObjectEntity> rows = _objects.Where(row => row.ClassId == classId);
        Assert.NotEmpty(rows);
        return rows;
    }
}
