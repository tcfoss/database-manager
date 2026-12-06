using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects.Components;

public record PgBackingSequence(ObjectIdentifier? Name = null, PgIdentityOptions? Options = null);
