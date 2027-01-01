using Apps2Samsung.Design;
using Apps2Samsung.Helpers;
using Avalonia.Controls;

namespace Apps2Samsung.Views
{
    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
            // The divider between the list and the page can be dragged (#1334).
            PaneDivider.Attach(PaneGrid, ListDivider,
                PaneWidths.SettingsListDefault, PaneWidths.SettingsListMin, PaneWidths.SettingsListMax, PaneWidths.SettingsPageMin,
                () => AppSettings.Default.SettingsListWidth, width => AppSettings.Default.SettingsListWidth = width);
        }
    }
}
