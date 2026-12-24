using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>recipes 資料夾中的 recipe，每種機台一份。</summary>
    public sealed class RecipeStore
    {
        private readonly string _folder;

        public RecipeStore(string folder) => _folder = folder;

        private sealed class Entry
        {
            public string Path = "";
            public Recipe Recipe = new Recipe();
        }

        public Recipe Find(string machineType)
        {
            var found = EntriesOf(machineType);
            if (found.Count != 1)
                throw new CfxFileException(IssueCodes.NoRecipe, machineType, found.Count);
            return found[0].Recipe;
        }

        public bool Exists(string machineType) => EntriesOf(machineType).Count > 0;

        /// <summary>儲存並取代同機台的 recipe，舊檔備份到 backup 資料夾。</summary>
        public void Save(Recipe recipe)
        {
            var old = EntriesOf(recipe.MachineType);

            Directory.CreateDirectory(_folder);
            string path = old.Count > 0 ? old[0].Path : Path.Combine(_folder, recipe.MachineType.ToLowerInvariant() + ".json");
            if (old.Count > 0)
            {
                string backup = Path.Combine(_folder, "backup");
                Directory.CreateDirectory(backup);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
                foreach (var entry in old)
                    File.Copy(entry.Path, Path.Combine(backup, $"{Path.GetFileNameWithoutExtension(entry.Path)}.{stamp}.json"), overwrite: true);
                foreach (var extra in old.Skip(1))
                    File.Delete(extra.Path);   // 同機台只能有一份，多餘的已在上面備份
            }
            File.WriteAllText(path, recipe.ToJson());
        }

        private List<Entry> EntriesOf(string machineType) =>
            Directory.Exists(_folder)
                ? Directory.GetFiles(_folder, "*.json").Select(p => new Entry { Path = p, Recipe = Recipe.Load(p) })
                    .Where(e => e.Recipe.MachineType == machineType).ToList()
                : new List<Entry>();
    }
}
