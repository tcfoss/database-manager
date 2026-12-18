using Microsoft.EntityFrameworkCore;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgContextTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContext _context = fixture.Context;

    [Fact]
    public void CatalogModelSupportsNpgsql()
    {
        var options = new DbContextOptionsBuilder<PgContext>().UseNpgsql().Options;
        using var context = new PgContext(options);

        Assert.Equal(_context.Model.GetEntityTypes().Count(), context.Model.GetEntityTypes().Count());
    }

    [Fact]
    public void LibraryRangeLinksToItsSubtypeAndMultirange()
    {
        var ranges =
            from range in _context.RangeTypes
            join type in _context.DataTypes on range.DataTypeId equals type.DataTypeId
            join subtype in _context.DataTypes on range.SubtypeId equals subtype.DataTypeId
            join multirange in _context.DataTypes on range.MultirangeTypeId equals multirange.DataTypeId
            where type.Name == "closure_period"
            select new { Subtype = subtype.Name, Multirange = multirange.Name };

        var result = Assert.Single(ranges);
        Assert.Equal("date", result.Subtype);
        Assert.Equal("closure_periods", result.Multirange);
    }

    [Fact]
    public void LibraryPartitionLinksToItsParent()
    {
        var partitions =
            from child in _context.Relations
            join inheritance in _context.RelationInheritances on child.RelationId equals inheritance.RelationId
            join parent in _context.Relations on inheritance.ParentRelationId equals parent.RelationId
            join partitioning in _context.PartitionedTables on parent.RelationId equals partitioning.RelationId
            where child.Name == "branch_closure_2026" && child.IsPartition
            select new { parent.Name, partitioning.Strategy };

        var result = Assert.Single(partitions);
        Assert.Equal("branch_closure", result.Name);
        Assert.Equal('r', result.Strategy);
    }

    [Fact]
    public void LibraryRoutineLinksToExtensionMemberAndRetainsItsComment()
    {
        var routine = Assert.Single(_context.Routines.Where(routine => routine.Name == "title_similarity"));
        var similarity = Assert.Single(_context.Routines.Where(routine => routine.Name == "similarity"));
        var extension = Assert.Single(_context.Extensions.Where(extension => extension.Name == "pg_trgm"));

        var call = Assert.Single(_context.Dependencies.Where(dependency =>
            dependency.ObjectId == routine.RoutineId && dependency.ReferencedObjectId == similarity.RoutineId));
        Assert.Equal(call.ObjectClassId, call.ReferencedObjectClassId);
        Assert.Single(_context.Dependencies.Where(dependency =>
            dependency.ObjectClassId == call.ReferencedObjectClassId
            && dependency.ObjectId == similarity.RoutineId
            && dependency.ReferencedObjectId == extension.ExtensionId
            && dependency.DependencyKind == 'e'));
        Assert.Single(_context.ObjectComments.Where(comment =>
            comment.ObjectClassId == call.ObjectClassId && comment.ObjectId == routine.RoutineId));
    }
}
