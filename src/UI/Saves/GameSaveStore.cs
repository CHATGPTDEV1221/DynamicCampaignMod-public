using System.Collections.Generic;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;
using Store = DynamicCampaignMod.Game.Session.Saves;

namespace DynamicCampaignMod.UI.Saves
{
    // ((Rework Q4.3) A campaign's saves for the screens: Game/Session/Saves, in the game's user folder.)
    internal sealed class GameSaveStore : ISaveStore
    {
        private readonly CampaignDefinition _definition;

        private readonly bool _hosting;

        public GameSaveStore(CampaignDefinition definition, bool hosting = false)
        {
            _hosting = hosting;
            _definition = definition;
        }

        public Task<List<SaveEntry>> List() => Store.ListOffFrame(_definition, _hosting);
        public string Save(string name, SaveEntry expected) => Store.SaveSelected(name, expected);
        public string Load(SaveEntry entry) => Store.Load(entry, _definition);
        public string Delete(SaveEntry entry) => Store.Delete(entry);
    }
}
