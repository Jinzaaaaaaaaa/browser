using System.Text.Json.Serialization;

namespace SearchBrowser.Models;

public enum DownloadState
{
    InProgress,
    Paused,
    Completed,
    Interrupted,
    Cancelled
}

/// <summary>
/// Tracks an active or completed file download.
/// </summary>
public sealed class DownloadItem : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _fileName = string.Empty;
    private string _fullPath = string.Empty;
    private string _url = string.Empty;
    private long _bytesReceived;
    private long _totalBytes;
    private DownloadState _state = DownloadState.InProgress;
    private DateTime _startedUtc = DateTime.UtcNow;
    private Action? _pauseAction;
    private Action? _resumeAction;
    private Action? _cancelAction;
    private string _failureReason = string.Empty;

    public string FailureReason
    {
        get => _failureReason;
        set
        {
            if (SetProperty(ref _failureReason, value ?? string.Empty))
                OnPropertyChanged(nameof(ProgressLabel));
        }
    }

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string FullPath
    {
        get => _fullPath;
        set => SetProperty(ref _fullPath, value);
    }

    public string Url
    {
        get => _url;
        set => SetProperty(ref _url, value);
    }

    public long BytesReceived
    {
        get => _bytesReceived;
        set
        {
            if (SetProperty(ref _bytesReceived, value))
            {
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressLabel));
            }
        }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (SetProperty(ref _totalBytes, value))
            {
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressLabel));
            }
        }
    }

    public DownloadState State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(ProgressLabel));
                OnPropertyChanged(nameof(CanPause));
                OnPropertyChanged(nameof(CanResume));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(ShowProgressBar));
            }
        }
    }

    public DateTime StartedUtc
    {
        get => _startedUtc;
        set => SetProperty(ref _startedUtc, value);
    }

    [JsonIgnore]
    public Action? PauseAction
    {
        get => _pauseAction;
        set
        {
            _pauseAction = value;
            OnPropertyChanged(nameof(CanPause));
        }
    }

    [JsonIgnore]
    public Action? ResumeAction
    {
        get => _resumeAction;
        set
        {
            _resumeAction = value;
            OnPropertyChanged(nameof(CanResume));
        }
    }

    [JsonIgnore]
    public Action? CancelAction
    {
        get => _cancelAction;
        set
        {
            _cancelAction = value;
            OnPropertyChanged(nameof(CanCancel));
        }
    }

    [JsonIgnore]
    public bool CanPause => State == DownloadState.InProgress && _pauseAction != null;

    [JsonIgnore]
    public bool CanResume => (State == DownloadState.Paused || State == DownloadState.Interrupted) && _resumeAction != null;

    [JsonIgnore]
    public bool CanCancel => (State == DownloadState.InProgress || State == DownloadState.Paused) && _cancelAction != null;

    [JsonIgnore]
    public bool IsCompleted => State == DownloadState.Completed;

    [JsonIgnore]
    public bool ShowProgressBar => State is DownloadState.InProgress or DownloadState.Paused;

    public void Pause() => _pauseAction?.Invoke();
    public void Resume() => _resumeAction?.Invoke();
    public void Cancel() => _cancelAction?.Invoke();

    public double ProgressPercent =>
        TotalBytes > 0 ? Math.Clamp((double)BytesReceived / TotalBytes * 100.0, 0, 100) : 0;

    public string ProgressLabel => State switch
    {
        DownloadState.Completed => FormatSize(TotalBytes > 0 ? TotalBytes : BytesReceived),
        DownloadState.Paused when TotalBytes > 0 => $"Paused · {FormatSize(BytesReceived)} / {FormatSize(TotalBytes)} ({ProgressPercent:0}%)",
        DownloadState.Paused => $"Paused · {FormatSize(BytesReceived)}",
        DownloadState.Interrupted => string.IsNullOrWhiteSpace(FailureReason) ? "Interrupted" : $"Interrupted · {FailureReason}",
        DownloadState.Cancelled => "Cancelled",
        _ when TotalBytes > 0 => $"{FormatSize(BytesReceived)} / {FormatSize(TotalBytes)} ({ProgressPercent:0}%)",
        _ => FormatSize(BytesReceived)
    };

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.0} MB";
        return $"{mb / 1024.0:0.00} GB";
    }
}
