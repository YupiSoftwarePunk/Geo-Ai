using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace doc_reader.Infrastructure.Persistence;

public static class PersistenceErrors
{
    public static bool IsDocumentAlreadyRegistered(Exception exception) => exception is DbUpdateException
    { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_documents_RelativePath" } };
    public static bool IsReferenceConflict(Exception exception) => exception is DbUpdateException
    { InnerException: PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } };
}
