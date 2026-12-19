using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using MySqlConnector;
using SME_supplychain.Extension;
using SME_supplychain.Models;
using System.Data;
using System.Text;

namespace BaseProject.Factory
{
    public class DbConnectionFactory : IDisposable
    {
        private readonly ILogger<DbConnectionFactory> _logger;
        private readonly SystemSettings _systemSettings;
        private readonly Dictionary<ConnectionType, IDbTransaction> _transactions = new();
        private bool _disposed;

        public DbConnectionFactory(ILogger<DbContext> logger, IOptions<SystemSettings> systemSettings)
        {
            _logger = logger;
            _systemSettings = systemSettings.Value ?? throw new InvalidOperationException("SystemSettings is NULL.");

            if (_systemSettings.ConnectionDefault == null)
                throw new InvalidOperationException("SystemSettings.ConnectionDefault is NULL.");
        }

        /// <summary>
        /// 建立新的資料庫連線（短生命週期，用完需釋放）
        /// </summary>
        public IDbConnection CreateConnection(ConnectionType connectionType = ConnectionType.Default)
        {
            var sqlSettings = connectionType switch
            {
                ConnectionType.Default => _systemSettings.ConnectionDefault,
                ConnectionType.Common => _systemSettings.ConnectionCommon,
                _ => throw new InvalidOperationException($"Unsupported connection type: {connectionType}")
            };

            if (sqlSettings == null)
                throw new InvalidOperationException($"SQL settings for '{connectionType}' is NULL.");

            if (string.IsNullOrEmpty(sqlSettings.Server) || string.IsNullOrEmpty(sqlSettings.Database))
                throw new InvalidOperationException($"Database server or name is missing for '{connectionType}'");

            byte[] pwdBytes = DecryptPwdBytes(sqlSettings.Pwd);

            if (!Enum.TryParse<DbServerType>(sqlSettings.ServerType.ToUpper(), out var serverType))
                serverType = DbServerType.NONE;

            SystexConstants.dbServerType = serverType;

            return serverType switch
            {
                DbServerType.MYSQL => CreateMySqlConnection(sqlSettings.Server, sqlSettings.Port, sqlSettings.UserId, pwdBytes, sqlSettings.Database, sqlSettings.Charset),
                DbServerType.MSSQL => CreateMssqlConnection(sqlSettings.Server, sqlSettings.Port, sqlSettings.UserId, pwdBytes, sqlSettings.Database),
                _ => throw new InvalidOperationException("Invalid database server type.")
            };
        }

        /// <summary>
        /// 建立 MSSQL 連線字串（供 Hangfire 等需要純字串連線設定的元件使用）
        /// </summary>
        public string BuildMssqlConnectionString(ConnectionType connectionType = ConnectionType.Default)
        {
            var sqlSettings = connectionType switch
            {
                ConnectionType.Default => _systemSettings.ConnectionDefault,
                ConnectionType.Common => _systemSettings.ConnectionCommon,
                _ => throw new InvalidOperationException($"Unsupported connection type: {connectionType}")
            };

            if (sqlSettings == null)
                throw new InvalidOperationException($"SQL settings for '{connectionType}' is NULL.");

            if (!string.Equals(sqlSettings.ServerType, "MSSQL", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Hangfire storage requires an MSSQL connection, but '{connectionType}' is configured as '{sqlSettings.ServerType}'.");

            using var connection = CreateMssqlConnection(sqlSettings.Server, sqlSettings.Port, sqlSettings.UserId, DecryptPwdBytes(sqlSettings.Pwd), sqlSettings.Database);
            return connection.ConnectionString;
        }

        private MySqlConnection CreateMySqlConnection(string server, string port, string userId, byte[] pwdBytes, string database, string charset)
        {
            string pwd = null;
            try
            {
                pwd = Encoding.UTF8.GetString(pwdBytes);
                var builder = new MySqlConnectionStringBuilder
                {
                    Server = server,
                    Port = uint.Parse(port),
                    UserID = userId,
                    Password = pwd,
                    Database = database,
                    CharacterSet = charset,
                    AllowUserVariables = true
                };
                return new MySqlConnection(builder.ConnectionString);
            }
            finally
            {
                if (pwdBytes != null) Array.Clear(pwdBytes, 0, pwdBytes.Length);
                pwd = null;
            }
        }

        private SqlConnection CreateMssqlConnection(string server, string port, string userId, byte[] pwdBytes, string database)
        {
            string pwd = null;
            try
            {
                pwd = Encoding.UTF8.GetString(pwdBytes);
                var builder = new SqlConnectionStringBuilder
                {
                    DataSource = $"{server},{port}",
                    UserID = userId,
                    Password = pwd,
                    InitialCatalog = database,
                    IntegratedSecurity = false
                };
                return new SqlConnection(builder.ConnectionString);
            }
            finally
            {
                if (pwdBytes != null) Array.Clear(pwdBytes, 0, pwdBytes.Length);
                pwd = null;
            }
        }

        private byte[] DecryptPwdBytes(string encryptedPwd)
        {
            GetTokenInfo tokenInfo = new GetTokenInfo();
            byte[] keyBytes = Encoding.UTF8.GetBytes(tokenInfo.Key.Substring(0, 32));
            byte[] ivBytes = Encoding.UTF8.GetBytes(tokenInfo.Iv.Substring(0, 12));
            string decryptedPwd = StringExtension.AESDecrypt(encryptedPwd, keyBytes, ivBytes);
            Array.Clear(keyBytes, 0, keyBytes.Length);
            Array.Clear(ivBytes, 0, ivBytes.Length);
            return Encoding.UTF8.GetBytes(decryptedPwd);
        }

        /// <summary>
        /// 開啟交易（回傳同一個連線與交易物件）
        /// </summary>
        public IDbTransaction BeginTransaction(ConnectionType connectionType = ConnectionType.Default)
        {
            if (_transactions.ContainsKey(connectionType))
                throw new InvalidOperationException($"A transaction is already in progress for {connectionType}.");

            var connection = CreateConnection(connectionType);
            connection.Open();
            var transaction = connection.BeginTransaction();
            _transactions[connectionType] = transaction;
            return transaction;
        }

        public void CommitTransaction(ConnectionType connectionType = ConnectionType.Default)
        {
            if (!_transactions.TryGetValue(connectionType, out var transaction) || transaction == null)
                throw new InvalidOperationException($"No transaction in progress for {connectionType}.");

            transaction.Commit();
            transaction.Connection?.Dispose();
            transaction.Dispose();
            _transactions.Remove(connectionType);
        }

        public void RollbackTransaction(ConnectionType connectionType = ConnectionType.Default)
        {
            if (!_transactions.TryGetValue(connectionType, out var transaction) || transaction == null)
                throw new InvalidOperationException($"No transaction in progress for {connectionType}.");

            transaction.Rollback();
            transaction.Connection?.Dispose();
            transaction.Dispose();
            _transactions.Remove(connectionType);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed) return;

            if (disposing)
            {
                foreach (var tran in _transactions.Values)
                {
                    try
                    {
                        tran?.Dispose();
                        tran?.Connection?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "Dispose: 無法釋放 transaction/connection");
                    }
                }
                _transactions.Clear();
            }

            _disposed = true;
        }
    }
}
