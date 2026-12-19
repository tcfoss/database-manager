using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

/// <summary>One row of <see cref="PgDefinitionSql.DeparsedPolicies"/>.</summary>
[Keyless]
public record DeparsedPolicyEntity
{
    [Column("policy_id", TypeName = "oid")]
    public uint PolicyId { get; set; }

    [Column("using_definition")]
    public string? UsingDefinition { get; set; }

    [Column("check_definition")]
    public string? CheckDefinition { get; set; }
}
