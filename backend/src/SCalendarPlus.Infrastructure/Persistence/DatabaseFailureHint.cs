using System.Net.Sockets;
using Npgsql;

namespace SCalendarPlus.Infrastructure.Persistence;

/// <summary>One line on what to check, for the setup mistakes that make the database unusable at deployment.</summary>
internal static class DatabaseFailureHint
{
    public static string For(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            switch (ex)
            {
                case PostgresException { SqlState: PostgresErrorCodes.InvalidPassword or PostgresErrorCodes.InvalidAuthorizationSpecification }:
                    return "the database rejected the user name or password in the connection string";
                case PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName }:
                    return "the database named in the connection string does not exist";
                case PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }:
                    return "the database user is not allowed to create tables or extensions";
                case PostgresException postgres:
                    return $"PostgreSQL error {postgres.SqlState}, see the exception";
                case SocketException or TimeoutException:
                    return "the database is not reachable; check the host name, the port and that both containers share a network";
                case ArgumentException when ex.GetType() == typeof(ArgumentException): // not ArgumentNullException etc.
                    return "the connection string is malformed; expected postgres://user:password@host:5432/database or "
                        + "Host=…;Database=…;Username=…;Password='…'";
            }
        }

        return "see the exception";
    }
}
