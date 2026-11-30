using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 给右键菜单套一层深色样式，和面板/设置窗口一致（系统默认的白底菜单太跳）。
    /// 样式解析失败就静默跳过，菜单退回系统默认外观，不影响功能。
    /// </summary>
    internal static class DarkMenu
    {
        private static ResourceDictionary _styles;

        public static void Apply(ContextMenu menu)
        {
            if (menu == null) return;

            ResourceDictionary dict = Load();
            if (dict == null) return;

            if (dict["DockMenu"] is Style menuStyle) menu.Style = menuStyle;
            if (dict["DockMenuItem"] is Style itemStyle) menu.Resources[typeof(MenuItem)] = itemStyle;
            if (dict["DockSeparator"] is Style sepStyle) menu.Resources[typeof(Separator)] = sepStyle;
            if (dict["DockSubMenu"] is Style subStyle) menu.Resources[typeof(ContextMenu)] = subStyle;
        }

        private static ResourceDictionary Load()
        {
            if (_styles != null) return _styles;

            const string xaml = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <Style x:Key='DockMenu' TargetType='ContextMenu'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Foreground' Value='#F2FFFFFF'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='#F51B1B1D' BorderBrush='#2EFFFFFF' BorderThickness='1'
                  CornerRadius='10' Padding='5' Margin='0,0,12,12'>
            <Border.Effect>
              <DropShadowEffect BlurRadius='18' ShadowDepth='5' Opacity='0.45' Color='Black'/>
            </Border.Effect>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='DockSubMenu' TargetType='ContextMenu'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='#F51B1B1D' BorderBrush='#2EFFFFFF' BorderThickness='1'
                  CornerRadius='10' Padding='5' Margin='0,0,12,12'>
            <StackPanel IsItemsHost='True'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='DockMenuItem' TargetType='MenuItem'>
    <Setter Property='Foreground' Value='#F2FFFFFF'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='6' Padding='9,7'>
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='16'/>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='Auto'/>
              </Grid.ColumnDefinitions>
              <Path x:Name='Check' Data='M1,5 L4.2,8.2 L10,1.6' Stroke='#0A84FF' StrokeThickness='1.8'
                    Visibility='Collapsed' VerticalAlignment='Center' HorizontalAlignment='Left'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center'
                                RecognizesAccessKey='True'/>
              <TextBlock x:Name='Arrow' Grid.Column='2' Text='›' FontSize='13' Foreground='#66FFFFFF'
                         Visibility='Collapsed' VerticalAlignment='Center' Margin='10,0,0,0'/>
              <Popup x:Name='PART_Popup' Placement='Right' HorizontalOffset='-4'
                     IsOpen='{TemplateBinding IsSubmenuOpen}' AllowsTransparency='True' Focusable='False'
                     PopupAnimation='Fade'>
                <Border Background='#F51B1B1D' BorderBrush='#2EFFFFFF' BorderThickness='1' CornerRadius='10' Padding='5'>
                  <StackPanel IsItemsHost='True'/>
                </Border>
              </Popup>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='#1FFFFFFF'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Check' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='Role' Value='SubmenuHeader'>
              <Setter TargetName='Arrow' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Opacity' Value='0.4'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='DockSeparator' TargetType='Separator'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'>
          <Border Height='1' Background='#1FFFFFFF' Margin='8,4'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

</ResourceDictionary>";

            try
            {
                _styles = (ResourceDictionary)XamlReader.Parse(xaml);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("右键菜单样式加载失败: " + ex.Message);
                _styles = null;
            }

            return _styles;
        }
    }
}
