using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ScriptDock.Core.Models;

namespace ScriptDock.App.Converters;

/// <summary>DisplayStatus -> pincel de status definido no tema.</summary>
public sealed class StatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            DisplayStatus.Executando => "StatusRunningBrush",
            DisplayStatus.Sucesso => "StatusSuccessBrush",
            DisplayStatus.Erro => "StatusErrorBrush",
            DisplayStatus.Pausado => "StatusPausedBrush",
            _ => "StatusWaitingBrush",
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>ExecutionStatus -> pincel (lista de execuções do visualizador).</summary>
public sealed class ExecutionStatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            ExecutionStatus.Running => "StatusRunningBrush",
            ExecutionStatus.Success => "StatusSuccessBrush",
            ExecutionStatus.Error or ExecutionStatus.Timeout => "StatusErrorBrush",
            ExecutionStatus.Cancelled => "StatusPausedBrush",
            _ => "StatusWaitingBrush",
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Visível se valor == parâmetro (enum por nome). Usado para mostrar campos por tipo de agendamento.</summary>
public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null || parameter is not string p) return Visibility.Collapsed;
        var names = p.Split('|', StringSplitOptions.TrimEntries);
        return names.Contains(value.ToString()) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is true;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Visível se a string não for vazia.</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
