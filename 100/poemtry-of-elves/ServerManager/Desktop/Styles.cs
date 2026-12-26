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
using P = System.IO.Path;
partial class Glass
{

    void StyleGlass()
    {
        var dict = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
 <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Style TargetType="TextBox">
   <Setter Property="Foreground" Value="#182C54"/>
   <Setter Property="SelectionBrush" Value="#629DFF"/>
   <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
    <Border x:Name="surface" Background="{TemplateBinding Background}" CornerRadius="10" BorderBrush="#E6FFFFFF" BorderThickness="1">
    <ScrollViewer x:Name="PART_ContentHost" Focusable="False" Margin="1"/></Border>
    <ControlTemplate.Triggers><Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="surface" Property="BorderBrush" Value="#548CFF"/></Trigger></ControlTemplate.Triggers>
   </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="CheckBox">
   <Setter Property="Cursor" Value="Hand"/><Setter Property="Foreground" Value="#182C54"/>
   <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
    <StackPanel Orientation="Horizontal">
     <Border x:Name="rail" Background="#556987AF" BorderBrush="#BBFFFFFF" BorderThickness="1" Width="39" Height="22" CornerRadius="11">
      <Ellipse x:Name="handle" Width="16" Height="16" Margin="2" Fill="White" HorizontalAlignment="Left"/>
     </Border>
     <ContentPresenter VerticalAlignment="Center" Margin="9,0,0,0"/>
    </StackPanel>
    <ControlTemplate.Triggers><Trigger Property="IsChecked" Value="True"><Setter TargetName="rail" Property="Background" Value="#346CF2"/><Setter TargetName="handle" Property="HorizontalAlignment" Value="Right"/></Trigger>
    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="rail" Property="BorderBrush" Value="#5086F8"/></Trigger></ControlTemplate.Triggers>
   </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="ComboBox">
   <Setter Property="Foreground" Value="#182C54"/>
   <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
    <Grid><ToggleButton Focusable="False" Cursor="Hand" IsChecked="{Binding IsDropDownOpen,RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}">
     <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
      <Border CornerRadius="10" Background="#CCFFFFFF" BorderBrush="White" BorderThickness="1">
       <Path Data="M0 0 L5 5 L10 0" Stroke="#345586" StrokeThickness="1.6" VerticalAlignment="Center" HorizontalAlignment="Right" Margin="0,0,14,0"/>
      </Border>
     </ControlTemplate></ToggleButton.Template>
    </ToggleButton>
    <ContentPresenter IsHitTestVisible="False" Margin="12,9,32,9" Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" VerticalAlignment="Center"/>
    <Popup x:Name="PART_Popup" AllowsTransparency="True" PopupAnimation="Fade" Placement="Bottom" IsOpen="{TemplateBinding IsDropDownOpen}">
     <Border Margin="0,3" CornerRadius="10" Padding="6" Background="#FAF8FBFF" BorderThickness="1" BorderBrush="#BFD3F6" MinWidth="{Binding ActualWidth,RelativeSource={RelativeSource TemplatedParent}}">
      <ScrollViewer MaxHeight="315" VerticalScrollBarVisibility="Auto"><ItemsPresenter/></ScrollViewer>
     </Border>
    </Popup></Grid>
   </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="ComboBoxItem"><Setter Property="Padding" Value="10,7"/></Style>
 </ResourceDictionary>
 """);
        Resources.MergedDictionaries.Add(dict);
    }
}
