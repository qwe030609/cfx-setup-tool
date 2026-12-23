using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CfxSetup.ViewModels
{
    /// <summary>
    /// AE 模式只能執行設定與查看清單；T1B 模式可使用全部功能，需要密碼。
    /// 目的是防止誤操作：能刪改工具資料夾的人仍可繞過，真正的權限要靠 Windows 資料夾權限。
    /// </summary>
    public sealed class AccessControl
    {
        public const int MinLength = 4;
        private const int Iterations = 50000;
        private readonly string _path;

        /// <summary>尚未設定密碼時以 T1B 模式開啟，才能進行第一次設定。</summary>
        public AccessControl(string path)
        {
            _path = path;
            IsT1B = !HasPassword;
        }

        public bool HasPassword => File.Exists(_path);
        public bool IsT1B { get; private set; }
        public event EventHandler? Changed;

        /// <summary>密碼正確時進入 T1B 模式。檔案損毀時一律視為錯誤，不會因此放行。</summary>
        public bool Login(string password)
        {
            if (!Verify(password))
                return false;
            SetMode(true);
            return true;
        }

        public void Logout()
        {
            if (HasPassword)
                SetMode(false);
        }

        public void SetPassword(string password)
        {
            if (!IsT1B)
                throw new InvalidOperationException("T1B mode required");
            if (password.Length < MinLength)
                throw new ArgumentException("Password too short", nameof(password));

            var salt = new byte[16];
            using (var random = RandomNumberGenerator.Create())
                random.GetBytes(salt);
            var json = new JObject
            {
                ["iterations"] = Iterations,
                ["salt"] = Convert.ToBase64String(salt),
                ["hash"] = Convert.ToBase64String(Hash(password, salt, Iterations)),
            };
            File.WriteAllText(_path, json.ToString(Formatting.Indented));
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private bool Verify(string password)
        {
            try
            {
                var json = JObject.Parse(File.ReadAllText(_path));
                var salt = Convert.FromBase64String((string?)json["salt"] ?? "");
                var expected = Convert.FromBase64String((string?)json["hash"] ?? "");
                int iterations = (int?)json["iterations"] ?? 0;
                return expected.Length == 32 && salt.Length >= 8 && iterations >= 1000 && iterations <= 1000000
                    && Hash(password, salt, iterations).SequenceEqual(expected);
            }
            catch (Exception ex) when (ex is JsonException || ex is FormatException || ex is OverflowException || ex is ArgumentException
                                       || ex is InvalidCastException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static byte[] Hash(string password, byte[] salt, int iterations)
        {
            using var derive = new Rfc2898DeriveBytes(password, salt, iterations);
            return derive.GetBytes(32);
        }

        private void SetMode(bool t1b)
        {
            if (IsT1B == t1b)
                return;
            IsT1B = t1b;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
