using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TiaOpennessWpf.Models;

/// <summary>PLC 用户常量行模型（用于变量页面常量 DataGrid）。</summary>
public sealed class ConstantRow : INotifyPropertyChanged
{
    private string _name = "";
    private string _dataType = "Int";
    private string _value = "0";
    private string _comment = "";

    public string Name { get => _name; set { _name = value; OnPropertyChanged(); } }
    public string DataType { get => _dataType; set { _dataType = value; OnPropertyChanged(); } }
    public string Value { get => _value; set { _value = value; OnPropertyChanged(); } }
    public string Comment { get => _comment; set { _comment = value; OnPropertyChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
