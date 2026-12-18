using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

/// <summary>One row of <see cref="PgDefinitionSql.DeparsedColumns"/>.</summary>
[Keyless]
public record DeparsedColumnEntity
{
    [Column("relation_id", TypeName = "oid")]
    public uint RelationId { get; set; }

    [Column("column_number")]
    public short ColumnNumber { get; set; }

    [Column("type_definition")]
    public required string TypeDefinition { get; set; }

    [Column("default_definition")]
    public string? DefaultDefinition { get; set; }
}
