using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

partial class Glass
{
    sealed record Offer(long Number, ProductView Product, long Count, long Price, string Seller);

    static DataGrid AuctionTable(Panel host)
    {
        var grid = Put(host, new DataGrid
        {
            AutoGenerateColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserResizeRows = false,
            IsReadOnly = true, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = B("#247798C5"), RowBackground = B("#BCFFFFFF"),
            AlternatingRowBackground = B("#9EEFF5FF"), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, MaxHeight = 204, ColumnHeaderHeight = 32, RowHeight = 43,
            FontSize = 13, Foreground = B(navy), Visibility = Visibility.Collapsed
        });
        var header = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        header.Setters.Add(new Setter(BackgroundProperty,B("#E7EFF5FF")));
        header.Setters.Add(new Setter(ForegroundProperty,B(muted)));
        header.Setters.Add(new Setter(PaddingProperty,new Thickness(9,0,0,0)));
        grid.ColumnHeaderStyle = header;
        var text = new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
        text.Setters.Add(new Setter(MarginProperty,new Thickness(9,0,4,0)));
        text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        void Column(string title,string path,double size,string format=null) => grid.Columns.Add(
            new DataGridTextColumn {Header=title,Binding=new Binding(path){StringFormat=format},
                Width=new DataGridLength(size,DataGridLengthUnitType.Star),ElementStyle=text});
        Column("挂单编号","Number",1.0);
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header="物品",SortMemberPath="Product.Name",ClipboardContentBinding=new Binding("Product.Name"),
            Width=new DataGridLength(3,DataGridLengthUnitType.Star),
            CellTemplate=(DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <DockPanel Margin="9,0,5,0" ToolTip="{Binding Product}">
                <Border Width="28" Height="28" Margin="0,0,9,0" Background="#160C3573" CornerRadius="4">
                  <Grid><TextBlock x:Name="missing" Text="?" VerticalAlignment="Center" HorizontalAlignment="Center" Visibility="Collapsed"/>
                    <Image Source="{Binding Product.Icon}" Stretch="Uniform" RenderOptions.BitmapScalingMode="NearestNeighbor"/>
                  </Grid>
                </Border>
                <TextBlock Text="{Binding Product.Name}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
              </DockPanel>
              <DataTemplate.Triggers>
                <DataTrigger Binding="{Binding Product.Icon}" Value="{x:Null}"><Setter TargetName="missing" Property="Visibility" Value="Visible"/></DataTrigger>
              </DataTemplate.Triggers>
            </DataTemplate>
            """)
        });
        Column("物品 ID","Product.Id",1.26);
        Column("数量","Count",.76,"{0:N0}");
        Column("单价","Price",1.36,"{0:N0}");
        Column("卖家","Seller",1.35);
        return grid;
    }

    static async Task QueryOffers(DataGrid grid, TextBlock label, string path, string item, string number)
    {
        grid.Visibility = Visibility.Collapsed;
        label.Text = "正在读取拍卖行…";
        try
        {
            ProductCatalog catalog = null;
            try { catalog = await Products.Value; } catch { /* Manual listing lookup also works without items.json. */ }
            var results = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                using var doc = JsonDocument.Parse(file);
                var rows = doc.RootElement.GetProperty("Listings");
                var listings = new List<Offer>();
                foreach (var record in rows.EnumerateArray())
                {
                    if (number != "" && record.GetProperty("Id").ToString() != number) continue;
                    string seller = record.GetProperty("SellerName").ToString();
                    if (item == "" ? number == "" && seller != "GM手动上架" : record.GetProperty("ItemId").ToString() != item) continue;
                    int key = record.GetProperty("ItemId").GetInt32();
                    var p = catalog?.ById.GetValueOrDefault(key)?.Preview() ?? new ProductView(key,"未收录物品","未知",null);
                    listings.Add(new Offer(record.GetProperty("Id").GetInt64(),p,record.GetProperty("Count").GetInt64(),
                        record.GetProperty("UnitPrice").GetInt64(),seller));
                    if (listings.Count > 100) break;
                }
                return listings;
            });
            grid.ItemsSource = results.Take(100).ToArray();
            if (results.Count > 0) grid.Visibility = Visibility.Visible;
            label.Text = results.Count switch
            {
                0 => "没有符合条件的挂单。", >100 => "显示前 100 条匹配挂单，可按编号继续查找。",
                _ => $"找到 {results.Count} 条挂单"
            };
        }
        catch { label.Text = "挂单读取失败，请检查拍卖行数据。"; throw; }
    }

    bool ConfirmOffer(ProductView product,int id,int count,int unit,int total,int hours)
        => ConfirmProduct(product,id,"确认上架",$"数量  {count:N0}     单价  {unit:N0}     时长  {hours} 小时",$"总价  {total:N0} 金币");

    bool ConfirmProduct(ProductView product,int id,string action,string summary,string totalText)
    {
        if(product?.ReferenceOnly==true)
            throw new InvalidOperationException("这是图鉴编号，请选择对应的装备或道具。");
        var dialog = new Window
        {
            Owner=this,Title=action,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=460, SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize,
            Background=B("#F2F6FF"),FontFamily=FontFamily,ShowInTaskbar=false
        };
        var host = new StackPanel {Margin=new Thickness(24,20,24,20)};
        dialog.Content=host;
        Put(host,new ContentControl {ContentTemplate=PreviewTemplate.Value,
            Content=product ?? new ProductView(id,"手动输入物品","未匹配",null)});
        var details=T(host,summary,14,muted,false,6);
        details.Margin=new Thickness(0,18,0,6);
        details.TextWrapping=TextWrapping.Wrap;
        T(host,totalText,18,navy,true,20);
        var actions=Stack(host,true);
        actions.HorizontalAlignment=HorizontalAlignment.Right;
        Act(actions,"取消",()=>dialog.DialogResult=false).IsCancel=true;
        Act(actions,action,()=>dialog.DialogResult=true,true);
        return dialog.ShowDialog()==true;
    }
}
