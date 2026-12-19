using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

/// <summary>One row of <see cref="PgDefinitionSql.DeparsedRelations"/>.</summary>
[Keyless]
public record DeparsedRelationEntity
{
    [Column("relation_id", TypeName = "oid")]
    public uint RelationId { get; set; }

    [Column("index_definition")]
    public string? IndexDefinition { get; set; }

    [Column("view_query")]
    public string? ViewQuery { get; set; }

    [Column("partition_key")]
    public string? PartitionKey { get; set; }

    [Column("partition_bound")]
    public string? PartitionBound { get; set; }

    [Column("toast_storage_options", TypeName = "text[]")]
    public string[]? ToastStorageOptions { get; set; }
}
