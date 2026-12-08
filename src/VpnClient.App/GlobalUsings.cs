// В проекте включены и WPF, и WinForms (трей): неявные using дают System.Drawing /
// System.Windows.Forms-конфликты имён. Псевдонимы закрепляют WPF-типы для всего проекта.
global using Application = System.Windows.Application;
global using Binding = System.Windows.Data.Binding;
global using Button = System.Windows.Controls.Button;
global using ComboBox = System.Windows.Controls.ComboBox;
global using UserControl = System.Windows.Controls.UserControl;
global using Brush = System.Windows.Media.Brush;
global using Brushes = System.Windows.Media.Brushes;
global using Color = System.Windows.Media.Color;
global using Pen = System.Windows.Media.Pen;
global using Point = System.Windows.Point;
global using Size = System.Windows.Size;
