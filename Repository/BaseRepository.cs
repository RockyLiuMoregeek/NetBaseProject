using Microsoft.Data.SqlClient;
using BaseProject.Context;
using BaseProject.Models;
using BaseProject.Utils;
using System.Data;

namespace BaseProject.Repository
{
    public abstract class BaseRepository
    {
        protected readonly DbConnectionFactory dbConnectionFactory;

        protected BaseRepository(DbConnectionFactory dbConnectionFactory)
        {
            this.dbConnectionFactory = dbConnectionFactory ?? throw new ArgumentNullException(nameof(dbConnectionFactory));
        }

        /// <summary>
        /// 建立新的資料庫連線（用完即釋放）
        /// </summary>
        protected IDbConnection CreateConnection(ConnectionType connectionType = ConnectionType.Default)
        {
            var conn = dbConnectionFactory.CreateConnection(connectionType);
            conn.Open();
            return conn;
        }

        /// <summary>
        /// 在指定連線上執行（不回傳結果）
        /// </summary>
        protected async Task WithConnection(Func<IDbConnection, Task> action, ConnectionType connectionType = ConnectionType.Default)
        {
            using var conn = CreateConnection(connectionType);
            await action(conn);
        }

        /// <summary>
        /// 在指定連線上執行（有回傳結果）
        /// </summary>
        protected async Task<T> WithConnection<T>(Func<IDbConnection, Task<T>> func, ConnectionType connectionType = ConnectionType.Default)
        {
            using var conn = CreateConnection(connectionType);
            return await func(conn);
        }

        /// <summary>
        /// 執行 SQL，可選擇外部 Connection/Transaction（沒有的話自動開新連線）
        /// </summary>
        protected Task ExecWithOptionalTransaction(
            Func<IDbConnection, IDbTransaction, Task> action,
            IDbConnection connection = null,
            IDbTransaction transaction = null,
            ConnectionType connectionType = ConnectionType.Default)
        {
            if (connection != null)
            {
                return action(connection, transaction);
            }
            return WithConnection(conn => action(conn, transaction), connectionType);
        }

        /// <summary>
        /// 執行 SQL（有回傳結果），可選擇外部 Connection/Transaction（沒有的話自動開新連線）
        /// </summary>
        protected Task<TResult> ExecWithOptionalTransaction<TResult>(
            Func<IDbConnection, IDbTransaction, Task<TResult>> func,
            IDbConnection connection = null,
            IDbTransaction transaction = null,
            ConnectionType connectionType = ConnectionType.Default)
        {
            if (connection != null)
            {
                return func(connection, transaction);
            }
            return WithConnection(conn => func(conn, transaction), connectionType);
        }

        protected async Task BulkInsert<T>(IEnumerable<T> data, string tableName, IDbTransaction transaction)
        {
            if (transaction == null)
                throw new ArgumentNullException(nameof(transaction));

            var sqlTran = (SqlTransaction)transaction;
            var conn = (SqlConnection)transaction.Connection;

            var table = DataTableHelper.ToDataTable(data);
            using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, sqlTran)
            {
                DestinationTableName = tableName,
                BatchSize = 500,
                BulkCopyTimeout = 60
            };

            foreach (DataColumn col in table.Columns)
            {
                bulk.ColumnMappings.Add(col.ColumnName, col.ColumnName);
            }

            await bulk.WriteToServerAsync(table);
        }

    }

}
