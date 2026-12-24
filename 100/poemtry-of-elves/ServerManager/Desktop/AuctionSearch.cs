using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Pipes;
using System.Security.Cryptography;
using P=System.IO.Path;
partial class Glass {

    private sealed record Product(int Id, string Name, string Kind)
    {
        public override string ToString() => $"{Name}   ·   {Kind}   ·   {Id}";
    }

    private static readonly Lazy<Task<Product[]>> Products = new(() => Task.Run(() =>
    {
        using var file = File.OpenRead(FileAt("GmWeb/bin/Release/net10.0/items.json"));
        using var json = JsonDocument.Parse(file);
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("id").GetInt32() > 0)
            .Select(item => new Product(item.GetProperty("id").GetInt32(),
                item.GetProperty("name").ToString(), item.GetProperty("kind").ToString() switch
                {
                    "equipment" => "装备", "stackable" => "可堆叠", "material" => "材料",
                    "consumable" => "消耗品", "creature" => "宠物", "questitem" => "任务物品",
                    "skin" => "皮肤", _ => "其他"
                })).ToArray();
    }));

    static Product[] SearchProducts(Product[] products, string word)
    {
        bool numeric = int.TryParse(word, out int number);
        return products.Where(p => (numeric && p.Id == number) ||
                p.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => numeric && p.Id == number ? 0 :
                p.Name.Equals(word,StringComparison.OrdinalIgnoreCase) ? 1 :
                p.Name.StartsWith(word,StringComparison.OrdinalIgnoreCase) ? 2 : 3)
            .ThenBy(p => p.Name.Length).ThenBy(p => p.Id).Take(101).ToArray();
    }

    static Func<string> WireSearch(TextBox keyword, ComboBox choices, TextBox id, TextBlock hint)
    {
        int version = 0;
        Product chosen = null;
        choices.SelectionChanged += (_,_) =>
        {
            if (choices.SelectedItem is not Product p) return;
            chosen = p;
            id.Text = p.Id.ToString();
            hint.Text = "已选择  " + p + "，可继续填写数量和单价。";
        };
        id.TextChanged += (_,_) =>
        {
            if (chosen == null || chosen.Id.ToString() == id.Text.Trim()) return;
            chosen = null;
            choices.SelectedIndex = -1;
            hint.Text = "已改为手动输入物品 ID。";
        };
        keyword.TextChanged += async (_,_) =>
        {
            int request = ++version;
            string word = keyword.Text.Trim();
            choices.IsDropDownOpen = false;
            choices.ItemsSource = null;
            chosen = null;
            id.Clear();
            hint.Text = word.Length == 0 ? "输入物品名称查询，或直接填写物品 ID。" : "正在匹配物品…";
            if (word.Length == 0) return;
            try
            {
                await Task.Delay(250);
                if (request != version) return;
                var products = await Products.Value;
                if (request != version) return;
                var list = await Task.Run(() => SearchProducts(products, word));
                if (request != version) return;
                choices.ItemsSource = list.Take(100).ToArray();
                hint.Text = list.Length switch
                {
                    0 => "未找到匹配物品，请换个关键词或手动填写 ID。",
                    >100 => "仅显示前 100 项，请在右侧选择或继续输入名称。",
                    _ => $"找到 {list.Length} 项，请在右侧选择物品。"
                };
                if (list.Length == 1 && id.Text.Length == 0) choices.SelectedIndex = 0;
            }
            catch (Exception ex) { if(request==version)hint.Text="物品索引读取失败，可手动填写 ID。"+ex.Message; }
        };
        keyword.KeyDown += (_,e) =>
        {
            if(e.Key != System.Windows.Input.Key.Enter || choices.Items.Count == 0)return;
            choices.Focus();choices.IsDropDownOpen = true;e.Handled = true;
        };
        return () => chosen?.Name ?? "手动输入物品";
    }
}
