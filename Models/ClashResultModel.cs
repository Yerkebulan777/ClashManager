using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using ClashManager.ViewModels;


namespace ClashManager.Models
{
    internal sealed class ClashResultModel : ViewModelBase
    {
        public string DisplayName { get; }
        public string Description { get; }
        public string Comment { get; set; }

        private readonly SavedItem clashItem;
        public ClashResultModel(ClashResult result)
        {
            clashItem = result.CreateCopy();
            DisplayName = result.DisplayName;
            Comment = result.Status.ToString();
            Description = GetClashResultDescription();
        }


        private string GetClashResultDescription()
        {
            string output = string.Empty;
            if (clashItem is ClashResult result)
            {
                string item1 = result.Item1.DisplayName;
                string item2 = result.Item2.DisplayName;
                output = $"{item1} X {item2}";
            }
            return output;
        }


    }

}
