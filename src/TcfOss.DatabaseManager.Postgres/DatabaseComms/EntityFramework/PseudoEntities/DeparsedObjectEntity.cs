using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

/// <summary>One row of <see cref="PgDefinitionSql.DeparsedObjects"/>.</summary>
[Keyless]
public record DeparsedObjectEntity
{
    /// <summary>The OID of the catalog holding the object, as in <c>pg_depend.classid</c>.</summary>
    [Column("class_id", TypeName = "oid")]
    public uint ClassId { get; set; }

    [Column("object_id", TypeName = "oid")]
    public uint ObjectId { get; set; }

    [Column("definition")]
    public required string Definition { get; set; }
}
