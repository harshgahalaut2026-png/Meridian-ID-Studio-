# UI audit and plan

Basis: themes, shell, dashboard, login and shared controls read in full; other views scanned by pattern only. Nothing built or rendered.

| Screen (Views/) | ViewModel | Finding / proposed change | Risk |
|---|---|---|---|
| MainWindow | Main | Dark sidebar, "Temporary project identity" subtitle, "Light / Dark" label | Nav bindings |
| LoginWindow | Login | Inherits tokens; check height at 150% scaling | Password code-behind |
| DashboardView + StatCard | Dashboard | Six competing quick actions; fixed activity columns | Commands |
| DataView | Data | 3 buttons, grid; add empty state | Selection binding |
| CardholdersView | Cardholders | 21 buttons, local SmallButton style | Dynamic fields |
| CardDataView | CardData | Local SmallButton duplicates Cardholders | Source binding |
| BulkGenerationView | BulkGeneration | 30 buttons, 14 tabs, no StatusStrip in the view | Production wizard |
| DesignerView | Designer | 48 buttons, local ToolButton; group toolbar | Mouse handlers |
| CardImportWindow, PrintWindow | Import, Print | Standardise dialog footer | Dialog results |
| ImageToDesignView, ImageView, BarcodeView | matching | Consistent page margins and header | Image bindings |
| WebServicesView, SettingsView, AboutView | matching | Form grouping | Secrets fields |

Shared: themes, Controls.xaml, StatCard, StatusStrip; move SmallButton/ToolButton into Controls.xaml.
Not yet inspected: DialogService, code-behind, whether production history exists.

Sequence: tokens and controls; shell; Bulk production; Designer; Cardholders/CardData; remaining views; consistency pass. Run CI after each.

## Status after first pass
Changed: themes, Controls.xaml (including shared CompactButton), shell, Dashboard, Bulk Production, Designer, Cardholders, Card Data, Card Import.
Shared styling and/or margins only: Data, Image to Design, Image, Barcode, Web Services, Settings, About.
Shared styling only: Login, Print.
Open: visual check of every screen, small-window and 150% scaling check, form layouts on the smaller screens, sidebar subtitle text.
