using Npgsql;

namespace Backend.tests.Fixtures;

/// <summary>A throwaway database on the server named by POSTGRES_CONNECTION with a login of one connection, offered as the access <c>db</c>.</summary>
public sealed class QueryDatabase : IDisposable {
    const string Schema = """
        CREATE TABLE item (id int PRIMARY KEY, name text, secret text);
        INSERT INTO item VALUES (1, 'first', 'hidden-one'), (2, 'second', 'hidden-two');
        CREATE VIEW item_view AS SELECT * FROM item;
        CREATE MATERIALIZED VIEW item_copy AS SELECT * FROM item;
        CREATE SEQUENCE item_ids;
        CREATE FUNCTION bump() RETURNS int LANGUAGE sql AS 'UPDATE item SET name = ''changed'' RETURNING id';
        CREATE FUNCTION unlock() RETURNS int LANGUAGE plpgsql AS
        $$ BEGIN SET transaction_read_only = off; UPDATE item SET name = 'changed'; RETURN 1; END $$;
        CREATE FUNCTION shout(length int) RETURNS int LANGUAGE plpgsql AS
        $$ BEGIN RAISE NOTICE '%', repeat('x', length); RETURN 1; END $$;
        CREATE VIEW bumping AS SELECT bump() AS id;
        CREATE VIEW unlocking AS SELECT unlock() AS id;
        CREATE VIEW reopening AS SELECT set_config('transaction_read_only', 'off', true) AS done, bump() AS id;
        CREATE VIEW numbering AS SELECT nextval('item_ids') AS id;
        CREATE VIEW telling AS SELECT pg_notify('told', 'by the query')::text AS told;
        CREATE VIEW host_file AS SELECT pg_read_file('x') AS content;
        CREATE VIEW slow AS SELECT pg_sleep(60)::text AS slept;
        CREATE VIEW endless AS SELECT set_config('statement_timeout', '0', true) AS done, pg_sleep(60)::text AS slept;
        CREATE VIEW steps AS SELECT n, pg_sleep(0.5)::text AS slept FROM generate_series(1, 40) n;
        CREATE VIEW shouting AS SELECT shout(100000000) AS told
        """;

    const string HidingViews = "bumping, unlocking, reopening, numbering, telling, host_file, slow, endless, steps, shouting";

    readonly string administrator;
    readonly string name = "divoid_query_" + Guid.NewGuid().ToString("N")[..12];
    readonly string password = Guid.NewGuid().ToString("N");

    /// <summary>Creates the database, its tables and its login.</summary>
    /// <param name="writes">Whether the login may change the data, otherwise it reads <c>id</c> and <c>name</c> only.</param>
    public QueryDatabase(bool writes = false) {
        string? configured = Environment.GetEnvironmentVariable("POSTGRES_CONNECTION");
        if (string.IsNullOrEmpty(configured))
            Assert.Ignore("POSTGRES_CONNECTION naming a PostgreSQL server with TLS is required for the query checks.");

        administrator = configured;
        Run(administrator, $"CREATE DATABASE {name}");
        Run(administrator, $"CREATE ROLE {name} LOGIN CONNECTION LIMIT 1 PASSWORD '{password}'");
        ConnectionString = new NpgsqlConnectionStringBuilder(administrator) { Database = name, Pooling = false }.ConnectionString;
        Run(ConnectionString, Schema);
        Run(ConnectionString, writes
            ? $"GRANT ALL ON item, item_ids TO {name}"
            : $"GRANT SELECT (id, name) ON item TO {name}");
        Run(ConnectionString, $"GRANT SELECT ON {HidingViews} TO {name}");
    }

    /// <summary>The connection string of the administrator to the database.</summary>
    public string ConnectionString { get; }

    /// <summary>The name of the login.</summary>
    public string Login => name;

    /// <summary>The configuration which offers this database to its login.</summary>
    /// <param name="rights">What the access is marked as.</param>
    /// <returns>The settings.</returns>
    public Dictionary<string, string?> Settings(string rights = "read") {
        NpgsqlConnectionStringBuilder server = new(ConnectionString);
        return Settings(server.Host!, server.Port, name, name, password, rights);
    }

    /// <summary>The configuration of a database access under the name <c>db</c>.</summary>
    /// <param name="host">The server.</param>
    /// <param name="port">The port.</param>
    /// <param name="database">The database.</param>
    /// <param name="user">The login.</param>
    /// <param name="secret">Its password.</param>
    /// <param name="rights">What the login may do, null to leave the mark out.</param>
    /// <returns>The settings.</returns>
    public static Dictionary<string, string?> Settings(string host, int port, string database, string user, string secret,
        string? rights = "read") {
        Dictionary<string, string?> settings = new() {
            ["Scripts:Access:db:Kind"] = "postgres",
            ["Scripts:Access:db:Description"] = "test database",
            ["Scripts:Access:db:Host"] = host,
            ["Scripts:Access:db:Port"] = port.ToString(),
            ["Scripts:Access:db:Database"] = database,
            ["Scripts:Access:db:User"] = user,
            ["Scripts:Access:db:Password"] = secret
        };
        if (rights != null)
            settings["Scripts:Access:db:Rights"] = rights;
        return settings;
    }

    /// <summary>Executes statements as the administrator.</summary>
    /// <param name="sql">The statements.</param>
    public void Execute(string sql) => Run(ConnectionString, sql);

    /// <summary>The first value of a query of the administrator.</summary>
    /// <param name="sql">The query.</param>
    /// <returns>The value.</returns>
    public T Scalar<T>(string sql) {
        using NpgsqlConnection connection = new(ConnectionString);
        connection.Open();
        using NpgsqlCommand command = new(sql, connection);
        return (T)command.ExecuteScalar()!;
    }

    /// <summary>The ids and names of the items as they are stored.</summary>
    /// <returns>One text of all of them.</returns>
    public string Items() => Scalar<string>("SELECT string_agg(id || ':' || name, ',' ORDER BY id) FROM item");

    /// <summary>How many sessions of the login sleep in <c>pg_sleep</c> now.</summary>
    /// <returns>The number.</returns>
    public long Sleeping() => Scalar<long>($"SELECT count(*) FROM pg_stat_activity WHERE usename = '{name}' AND wait_event = 'PgSleep'");

    /// <summary>How many sessions the login has now.</summary>
    /// <returns>The number.</returns>
    public long Sessions() => Scalar<long>($"SELECT count(*) FROM pg_stat_activity WHERE usename = '{name}'");

    /// <summary>How many sessions of the login wait inside a transaction.</summary>
    /// <returns>The number.</returns>
    public long InTransaction() =>
        Scalar<long>($"SELECT count(*) FROM pg_stat_activity WHERE usename = '{name}' AND state = 'idle in transaction'");

    /// <inheritdoc />
    public void Dispose() {
        Run(administrator, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        Run(administrator, $"DROP ROLE IF EXISTS {name}");
    }

    static void Run(string connectionString, string sql) {
        using NpgsqlConnection connection = new(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        connection.Open();
        using NpgsqlCommand command = new(sql, connection);
        command.ExecuteNonQuery();
    }
}
