using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media.Imaging;

partial class Glass
{
    sealed record Product(int Id, string Name, string Family)
    {
        public bool ReferenceOnly => Family is "creature" or "skin";
        public string Kind => Family switch
        {
            "equipment" => "装备", "stackable" => "可堆叠", "material" => "材料",
            "consumable" => "消耗品", "creature" => "宠物图鉴", "questitem" => "任务物品",
            "skin" => "皮肤图鉴", _ => "其他"
        };
        public ProductView Preview() => new(Id, Name, Kind, IconStore.Instance.Value?.Get(IconFile.Key(Id,Family)),ReferenceOnly);
    }

    sealed record ProductView(int Id,string Name,string Kind,BitmapSource Icon,bool ReferenceOnly=false)
    {
        public string Detail => ReferenceOnly ? $"图鉴编号 {Id}   ·   请选择对应道具" : $"{Kind}   ·   ID {Id}" + (Icon == null ? "   ·   暂无图标" : "");
        public override string ToString() => $"{Name}   ·   {Kind}   ·   {Id}";
    }

    sealed record ProductCatalog(Product[] All,Dictionary<int,Product> ById);

    static readonly Lazy<Task<ProductCatalog>> Products = new(() => Task.Run(() =>
    {
        using var file = File.OpenRead(FileAt("GmWeb/bin/Release/net10.0/items.json"));
        using var json = JsonDocument.Parse(file);
        var all = json.RootElement.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("id").GetInt32() > 0)
            .Select(item => new Product(item.GetProperty("id").GetInt32(),item.GetProperty("name").ToString(),
                item.GetProperty("kind").ToString())).ToArray();
        // Raw auction records carry an item ID only. Never use a creature/skin
        // with the same numeric ID in place of the actual inventory item.
        var byId = new Dictionary<int, Product>(all.Length);
        foreach (var product in all)
            if (!byId.TryAdd(product.Id,product) && !product.ReferenceOnly)
                byId[product.Id] = product;
        return new ProductCatalog(all,byId);
    }));

    static Product[] SearchProducts(Product[] products, string word)
    {
        bool numeric = int.TryParse(word, out int number);
        return products.Where(p => (numeric && p.Id == number) ||
                p.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => numeric && p.Id == number ? 0 :
                p.Name.Equals(word,StringComparison.OrdinalIgnoreCase) ? 1 :
                p.Name.StartsWith(word,StringComparison.OrdinalIgnoreCase) ? 2 : 3)
            .ThenBy(p => p.ReferenceOnly).ThenBy(p => p.Name.Length).ThenBy(p => p.Id).Take(101).ToArray();
    }

    static readonly Lazy<DataTemplate> ChoiceTemplate = new(() => (DataTemplate)XamlReader.Parse("""
    <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
        <Grid Width="372" ToolTip="{Binding}">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="38"/><ColumnDefinition Width="*"/>
                <ColumnDefinition Width="61"/><ColumnDefinition Width="84"/>
            </Grid.ColumnDefinitions>
            <Border Width="28" Height="28" Background="#170C3573" CornerRadius="4" HorizontalAlignment="Left">
              <Grid><TextBlock x:Name="missing" Text="?" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Collapsed"/>
                <Image Source="{Binding Icon}" Stretch="Uniform" RenderOptions.BitmapScalingMode="NearestNeighbor"/>
              </Grid>
            </Border>
            <TextBlock Grid.Column="1" Text="{Binding Name}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" Margin="0,0,6,0"/>
            <TextBlock Grid.Column="2" Text="{Binding Kind}" Foreground="#506586" FontSize="12" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="3" Text="{Binding Id}" Foreground="#506586" FontSize="13" VerticalAlignment="Center" HorizontalAlignment="Right"/>
        </Grid>
        <DataTemplate.Triggers>
            <DataTrigger Binding="{Binding Icon}" Value="{x:Null}"><Setter TargetName="missing" Property="Visibility" Value="Visible"/></DataTrigger>
        </DataTemplate.Triggers>
    </DataTemplate>
    """));

    static readonly Lazy<DataTemplate> PreviewTemplate = new(() => (DataTemplate)XamlReader.Parse("""
    <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
      <DockPanel ToolTip="{Binding}">
        <Border Width="44" Height="44" CornerRadius="6" Background="#151D4078" Margin="0,0,12,0">
          <Grid><TextBlock x:Name="missing" Text="?" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Collapsed"/>
            <Image Source="{Binding Icon}" Stretch="Uniform" RenderOptions.BitmapScalingMode="NearestNeighbor"/>
          </Grid>
        </Border>
        <StackPanel VerticalAlignment="Center">
          <TextBlock Text="{Binding Name}" Foreground="#182C54" FontSize="15" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
          <TextBlock Text="{Binding Detail}" Foreground="#506586" FontSize="12" Margin="0,3,0,0" TextTrimming="CharacterEllipsis"/>
        </StackPanel>
      </DockPanel>
      <DataTemplate.Triggers>
          <DataTrigger Binding="{Binding Icon}" Value="{x:Null}"><Setter TargetName="missing" Property="Visibility" Value="Visible"/></DataTrigger>
      </DataTemplate.Triggers>
    </DataTemplate>
    """));

    static Func<ProductView> WireSearch(TextBox keyword, ComboBox choices, TextBox id, TextBlock hint, ContentControl preview)
    {
        int version = 0, manualVersion = 0;
        ProductView chosen = null;
        choices.ItemTemplate = ChoiceTemplate.Value;
        preview.ContentTemplate = PreviewTemplate.Value;
        void Show(ProductView p)
        {
            preview.Content = chosen = p;
            preview.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
        }
        Show(null);
        choices.SelectionChanged += (_,_) =>
        {
            if (choices.SelectedItem is not ProductView p) return;
            manualVersion++;
            if (p.ReferenceOnly)
            {
                id.Clear();
                Show(p);
                hint.Text = "这是图鉴编号。请按名称选择对应的装备或道具。";
                return;
            }
            Show(p);
            id.Text = p.Id.ToString();
            hint.Text = "已选择物品，请核对数量、单价和时长。";
        };
        id.TextChanged += async (_,_) =>
        {
            int request = ++manualVersion;
            string input = id.Text.Trim();
            if (chosen != null && !chosen.ReferenceOnly && chosen.Id.ToString() == input) return;
            Show(null);
            choices.SelectedIndex = -1;
            if (input.Length == 0) { hint.Text = "输入物品名称查询，或直接填写物品 ID。"; return; }
            version++;
            if (!int.TryParse(input,out int key) || key <= 0) { hint.Text = "请输入有效的物品 ID。"; return; }
            hint.Text = "正在查找物品…";
            try
            {
                await Task.Delay(160);
                if (request != manualVersion) return;
                var catalog = await Products.Value;
                var p = await Task.Run(() => catalog.ById.GetValueOrDefault(key)?.Preview());
                if (request != manualVersion) return;
                Show(p);
                hint.Text = p == null ? "物品索引中未找到该 ID，请核对编号。" : "已按 ID 匹配物品，请核对名称和图标。";
            }
            catch (Exception ex) { if(request == manualVersion) hint.Text = "暂时无法预览，可手动填写 ID。" + ex.Message; }
        };
        keyword.TextChanged += async (_,_) =>
        {
            int request = ++version;
            manualVersion++;
            string word = keyword.Text.Trim();
            choices.IsDropDownOpen = false;
            choices.ItemsSource = null;
            Show(null);
            id.Clear();
            hint.Text = word.Length == 0 ? "输入物品名称查询，或直接填写物品 ID。" : "正在匹配物品…";
            if (word.Length == 0) return;
            try
            {
                await Task.Delay(200);
                if (request != version) return;
                var catalog = await Products.Value;
                if (request != version) return;
                var result = await Task.Run(() =>
                {
                    var list = SearchProducts(catalog.All,word);
                    return (Rows:list.Take(100).Select(p=>p.Preview()).ToArray(), More:list.Length > 100);
                });
                if (request != version) return;
                choices.ItemsSource = result.Rows;
                hint.Text = result.Rows.Length switch
                {
                    0 => "未找到匹配物品，请换个关键词或手动填写 ID。",
                    _ when result.More => "仅显示前 100 项，请在右侧选择或继续输入名称。",
                    _ => $"找到 {result.Rows.Length} 项，请在右侧选择物品。"
                };
                if (result.Rows.Length == 1 && id.Text.Length == 0) choices.SelectedIndex = 0;
            }
            catch (Exception ex) { if(request==version)hint.Text="物品索引读取失败，可手动填写 ID。"+ex.Message; }
        };
        keyword.KeyDown += (_,e) =>
        {
            if(e.Key != System.Windows.Input.Key.Enter || choices.Items.Count == 0)return;
            choices.Focus();choices.IsDropDownOpen = true;e.Handled = true;
        };
        return () => chosen;
    }
}
