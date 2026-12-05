using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public record PgTypeIdentity(ObjectIdentifier Name, DataType DataType, ObjectIdentifier? Owner = null);
