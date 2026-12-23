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

        public Recipe Find(string machineType)
        {
            var found = Directory.Exists(_folder)
                ? Directory.GetFiles(_folder, "*.json").Select(Recipe.Load).Where(r => r.MachineType == machineType).ToList()
                : new System.Collections.Generic.List<Recipe>();
            if (found.Count != 1)
                throw new CfxFileException(IssueCodes.NoRecipe, machineType, found.Count);
            return found[0];
        }
    }
}
