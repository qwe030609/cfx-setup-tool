using System;
using System.IO;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>目前使用的 SIE 清單，由各畫面共用。更新時先備份舊檔。</summary>
    public sealed class SieStore
    {
        private readonly string _path;

        public SieConfig Current { get; private set; } = SieConfig.Empty;
        public event EventHandler? Changed;

        public string FilePath => _path;

        public SieStore(string path) => _path = path;

        /// <summary>檔案不存在時使用空清單。</summary>
        public void Load()
        {
            if (File.Exists(_path))
                Current = SieConfig.Load(_path);
        }

        public void Update(SieConfig config)
        {
            if (File.Exists(_path))
            {
                string backup = Path.ChangeExtension(_path, DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".bak.json");
                File.Copy(_path, backup, overwrite: true);
            }
            config.Save(_path);
            Current = config;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
