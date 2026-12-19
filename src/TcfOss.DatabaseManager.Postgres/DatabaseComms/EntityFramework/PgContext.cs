using Microsoft.EntityFrameworkCore;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;

public sealed class PgContext(DbContextOptions<PgContext> options) : DbContext(options)
{
    public DbSet<SchemaEntity> Schemas { get; set; }
    public DbSet<RelationEntity> Relations { get; set; }
    public DbSet<ColumnEntity> Columns { get; set; }
    public DbSet<DataTypeEntity> DataTypes { get; set; }
    public DbSet<ConstraintEntity> Constraints { get; set; }
    public DbSet<IndexEntity> Indexes { get; set; }
    public DbSet<RoutineEntity> Routines { get; set; }
    public DbSet<TriggerEntity> Triggers { get; set; }
    public DbSet<RewriteRuleEntity> RewriteRules { get; set; }
    public DbSet<DependencyEntity> Dependencies { get; set; }
    public DbSet<ObjectCommentEntity> ObjectComments { get; set; }
    public DbSet<CollationEntity> Collations { get; set; }
    public DbSet<EnumLabelEntity> EnumLabels { get; set; }
    public DbSet<SequenceEntity> Sequences { get; set; }
    public DbSet<ColumnExpressionEntity> ColumnExpressions { get; set; }
    public DbSet<AccessMethodEntity> AccessMethods { get; set; }
    public DbSet<RangeTypeEntity> RangeTypes { get; set; }
    public DbSet<RelationInheritanceEntity> RelationInheritances { get; set; }
    public DbSet<PartitionedTableEntity> PartitionedTables { get; set; }
    public DbSet<ExtensionEntity> Extensions { get; set; }
    public DbSet<RoutineLanguageEntity> RoutineLanguages { get; set; }
    public DbSet<TablespaceEntity> Tablespaces { get; set; }
    public DbSet<OperatorClassEntity> OperatorClasses { get; set; }
    public DbSet<RoleEntity> Roles { get; set; }
    public DbSet<PolicyEntity> Policies { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PgContext).Assembly);
    }
}
