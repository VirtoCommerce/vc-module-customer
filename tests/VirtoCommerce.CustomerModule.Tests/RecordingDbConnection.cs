using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;

namespace VirtoCommerce.CustomerModule.Tests;

/// <summary>
/// Records transactions and commands instead of sending them to a database.
/// </summary>
internal sealed class RecordingDbConnection : DbConnection
{
    private ConnectionState _state = ConnectionState.Closed;

    public List<string> Log { get; } = [];

    /// <summary>
    /// Is thrown by the first command that saves changes.
    /// </summary>
    public Exception SaveException { get; set; }

    [AllowNull]
    public override string ConnectionString { get; set; } = "Server=unused;Database=unused";
    public override string Database => "unused";
    public override string DataSource => "unused";
    public override string ServerVersion => "16.00.0000";
    public override ConnectionState State => _state;

    public override void Open() => _state = ConnectionState.Open;
    public override void Close() => _state = ConnectionState.Closed;
    public override void ChangeDatabase(string databaseName) { }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        Log.Add("BEGIN");
        return new RecordingDbTransaction(this, isolationLevel);
    }

    protected override DbCommand CreateDbCommand() => new RecordingDbCommand(this);

    private sealed class RecordingDbTransaction(RecordingDbConnection connection, IsolationLevel isolationLevel) : DbTransaction
    {
        private bool _completed;

        public override IsolationLevel IsolationLevel => isolationLevel;
        protected override DbConnection DbConnection => connection;

        public override void Commit() => Complete("COMMIT");
        public override void Rollback() => Complete("ROLLBACK");

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_completed)
            {
                Rollback();
            }

            base.Dispose(disposing);
        }

        private void Complete(string result)
        {
            _completed = true;
            connection.Log.Add(result);
        }
    }

    private sealed class RecordingDbCommand(RecordingDbConnection connection) : DbCommand
    {
        [AllowNull]
        public override string CommandText { get; set; }
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection DbConnection { get; set; } = connection;
        protected override DbTransaction DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection { get; } = new SqlCommand().Parameters;

        public override int ExecuteNonQuery()
        {
            connection.Log.Add(CommandText);
            return 0;
        }

        public override void Cancel() { }
        public override void Prepare() { }
        public override object ExecuteScalar() => throw new NotSupportedException();
        protected override DbParameter CreateDbParameter() => new SqlParameter();

        // EF Core saves changes with a reader and expects one row for each deleted entity
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            connection.Log.Add("SAVE");

            if (connection.SaveException is { } exception)
            {
                connection.SaveException = null;
                throw exception;
            }

            var result = new DataTable();
            result.Columns.Add("Affected", typeof(int));
            result.Rows.Add(1);

            return result.CreateDataReader();
        }
    }
}
