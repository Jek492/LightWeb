using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;

namespace LightWeb.Downloads;

public enum DownloadState { InProgress, Completed, Failed }

public sealed class DownloadEntry : INotifyPropertyChanged
{
    public string FilePath { get; set; } = "";
    public string Url { get; set; } = "";
    public long Total { get; set; }
    public long Received { get; set; }
    public DownloadState State { get; set; }
    public string FailReason { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.Now;

    [JsonIgnore] public CoreWebView2DownloadOperation? Operation { get; set; }
    [JsonIgnore] public DateTime? Eta { get; set; }

    [JsonIgnore] public string FileName => Path.GetFileName(FilePath);
    [JsonIgnore] public bool InProgress => State == DownloadState.InProgress;
    [JsonIgnore] public double Progress => Total > 0 ? Received * 100.0 / Total : 0;
    [JsonIgnore] public bool Exists => File.Exists(FilePath);

    [JsonIgnore]
    public string StatusText => State switch
    {
        DownloadState.InProgress when Total > 0 => $"{Size(Received)} di {Size(Total)}{EtaText}",
        DownloadState.InProgress => Size(Received),
        DownloadState.Completed => Exists ? $"{Size(Total > 0 ? Total : Received)}  ·  {Started:dd/MM HH:mm}" : "File eliminato o spostato",
        _ => string.IsNullOrEmpty(FailReason) ? "Non riuscito" : FailReason,
    };

    string EtaText
    {
        get
        {
            if (Eta is not { } eta) return "";
            var left = eta - DateTime.Now;
            if (left.TotalSeconds < 1) return "";
            return left.TotalMinutes >= 1 ? $"  ·  {Math.Ceiling(left.TotalMinutes)} min" : $"  ·  {Math.Ceiling(left.TotalSeconds)} s";
        }
    }

    public static string Size(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>Elenco dei download condiviso da tutte le finestre, salvato tra una sessione e l'altra.</summary>
public sealed class DownloadManager
{
    static string FilePath => Path.Combine(AppSettings.Dir, "downloads.json");

    public ObservableCollection<DownloadEntry> Items { get; } = new();
    public event Action? Changed;

    public void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            foreach (var d in JsonSerializer.Deserialize<List<DownloadEntry>>(File.ReadAllText(FilePath)) ?? new())
            {
                if (d.State == DownloadState.InProgress) { d.State = DownloadState.Failed; d.FailReason = "Interrotto"; }
                Items.Add(d);
            }
        }
        catch { }
    }

    public void Save()
    {
        try
        {
            var list = Items.Where(d => !d.InProgress).Take(100).ToList();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list));
        }
        catch { }
    }

    public DownloadEntry Track(CoreWebView2DownloadOperation op, string path)
    {
        var d = new DownloadEntry
        {
            FilePath = path,
            Url = op.Uri,
            Total = (long)(op.TotalBytesToReceive ?? 0),
            Operation = op,
        };
        Items.Insert(0, d);

        op.BytesReceivedChanged += (_, _) =>
        {
            d.Received = op.BytesReceived;
            d.Total = (long)(op.TotalBytesToReceive ?? 0);
            var eta = op.EstimatedEndTime;
            d.Eta = eta > DateTime.Now && eta < DateTime.Now.AddDays(3) ? eta : null;
            d.Notify();
            Changed?.Invoke();
        };
        op.StateChanged += (_, _) =>
        {
            d.FilePath = op.ResultFilePath;
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                d.State = DownloadState.Completed;
                d.Received = op.BytesReceived;
                if (d.Total <= 0) d.Total = d.Received;
            }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                d.State = DownloadState.Failed;
                d.FailReason = op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "Annullato" : "Non riuscito";
            }
            else return;
            d.Operation = null;
            d.Notify();
            Save();
            Changed?.Invoke();
        };

        Changed?.Invoke();
        return d;
    }

    public void Remove(DownloadEntry d)
    {
        Items.Remove(d);
        Save();
        Changed?.Invoke();
    }

    public void ClearFinished()
    {
        foreach (var d in Items.Where(x => !x.InProgress).ToList()) Items.Remove(d);
        Save();
        Changed?.Invoke();
    }

    /// <summary>Avanzamento complessivo dei download in corso: null se non ce ne sono, -1 se non si conosce la dimensione.</summary>
    public double? ActiveProgress
    {
        get
        {
            var active = Items.Where(d => d.InProgress).ToList();
            if (active.Count == 0) return null;
            long total = active.Sum(d => d.Total);
            if (total <= 0) return -1;
            return active.Sum(d => d.Received) * 100.0 / total;
        }
    }
}
