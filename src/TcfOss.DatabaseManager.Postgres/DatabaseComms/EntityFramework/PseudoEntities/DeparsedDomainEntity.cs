using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

/// <summary>One row of <see cref="PgDefinitionSql.DeparsedDomains"/>.</summary>
[Keyless]
public record DeparsedDomainEntity
{
    [Column("type_id", TypeName = "oid")]
    public uint TypeId { get; set; }

    [Column("base_type")]
    public required string BaseType { get; set; }

    [Column("default_definition")]
    public string? DefaultDefinition { get; set; }
}
