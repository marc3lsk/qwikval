// WPF projects leave System.IO out of the implicit usings (name clashes with System.Windows.Shapes.Path – use
// System.Windows.Shapes.Path explicitly where a shape is meant).
global using System.IO;
global using Path = System.IO.Path;
