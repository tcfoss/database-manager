namespace TcfOss.DatabaseManager.Postgres.Configuration;

/// <summary>Installed operator classes and the type information needed to select them.</summary>
public sealed record PgOperatorClassCatalog(
    IReadOnlyList<PgOperatorClassCatalog.OperatorClass> Classes,
    IReadOnlyList<PgOperatorClassCatalog.CatalogType> Types,
    IReadOnlyList<PgOperatorClassCatalog.BinaryCast> BinaryCasts)
{
    public readonly record struct SchemaQualifiedName(string Schema, string Name);

    public sealed record OperatorClass(string AccessMethod, SchemaQualifiedName Name, SchemaQualifiedName InputType, bool IsDefault);

    public sealed record CatalogType(SchemaQualifiedName Name, string Kind, string Category, bool IsPreferred,
        SchemaQualifiedName? BaseType = null, SchemaQualifiedName? ArrayType = null, SchemaQualifiedName? ArrayElement = null);

    public readonly record struct BinaryCast(SchemaQualifiedName Source, SchemaQualifiedName Target);

    public static PgOperatorClassCatalog Empty { get; } = new([], [], []);
}
