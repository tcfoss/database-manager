using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

public record LocalNameBinding(Identifier Name, ItemType Type, Identifier? Label);
