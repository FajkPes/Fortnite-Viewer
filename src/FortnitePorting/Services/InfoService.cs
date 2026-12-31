using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.Utils;
using DynamicData;
using FluentAvalonia.UI.Controls;
using FortnitePorting.Models.API.Responses;
using FortnitePorting.Models.Information;
using FortnitePorting.Models.Supabase.Tables;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.Views;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using MessageData = FortnitePorting.Models.Information.MessageData;

namespace FortnitePorting.Services;

public partial class InfoService : ObservableObject, IService, ILogEventSink
{
    [ObservableProperty] private ObservableCollection<MessageData> _messages = [];
    [ObservableProperty] private DialogQueue _dialogQueue = new();
    [ObservableProperty] private BroadcastQueue _broadcastQueue = new();

    public SourceList<FPLogEvent> LogList = new();
    
    private readonly object _logLock = new();
    private readonly object _messageLock = new();
    
    public string LogFilePath;
    
    public DirectoryInfo LogsFolder => new(Path.Combine(App.ApplicationDataFolder.FullName, "Logs"));
    
    public InfoService()
    {
        TaskService.Exception += HandleException;
        
        Dispatcher.UIThread.UnhandledException += (sender, args) =>
        {
            args.Handled = true;
            HandleException(args.Exception);
        };
    }

    public void CreateLogger()
    {
        LogsFolder.Create();
        
        LogFilePath = Path.Combine(LogsFolder.FullName, $"FortnitePorting-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.log");
        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console(theme: AnsiConsoleTheme.Literate)
            .WriteTo.File(LogFilePath)
            .WriteTo.Sink(Info)
            .CreateLogger();
    }

    public void Message(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational, bool autoClose = true, string id = "", float closeTime = 3f, bool useButton = false, string buttonTitle = "", Action? buttonCommand = null, bool useProgress = false, int progressCurrent = 0, int progressTotal = 0)
    {
        Message(new MessageData(title, message, severity, autoClose, id, closeTime, useButton, buttonTitle, buttonCommand, useProgress, progressCurrent, progressTotal));
    }

    public void Message(MessageData data)
    {
        Dispatcher.UIThread.Post(() =>
        {
            lock (_messageLock)
                Messages.Add(data);
        });
        if (!data.AutoClose) return;
        
        TaskService.Run(async () =>
        {
            await Task.Delay((int) (data.CloseTime * 1000));
            
            Dispatcher.UIThread.Post(() =>
            {
                lock (_messageLock)
                    Messages.Remove(data);
            });
        });
    }
    
    public void UpdateMessage(string id, string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            lock (_messageLock)
            {
                var foundInfoBar = Messages.FirstOrDefault(infoBar => infoBar.Id == id);
                if (foundInfoBar is not null) foundInfoBar.Message = message;
            }
        });
    }
    
    public void UpdateTitle(string id, string title)
    {
        Dispatcher.UIThread.Post(() =>
        {
            lock (_messageLock)
            {
                var foundInfoBar = Messages.FirstOrDefault(infoBar => infoBar.Id == id);
                if (foundInfoBar is not null) foundInfoBar.Title = title;
            }
        });
    }
    
    public void UpdateMessageProgress(string id, int current, int total)
    {
        Dispatcher.UIThread.Post(() =>
        {
            lock (_messageLock)
            {
                var foundInfoBar = Messages.FirstOrDefault(infoBar => infoBar.Id == id);
                if (foundInfoBar is null) return;
                foundInfoBar.UseProgress = true;
                foundInfoBar.ProgressCurrent = current;
                foundInfoBar.ProgressTotal = total;
            }
        });
    }

    public void CloseMessage(string id)
    {
        Dispatcher.UIThread.Post(() =>
        {
            lock (_messageLock)
                Messages.RemoveAll(info => info.Id == id);
        });
    }
    
    public void Dialog(string title, string? message = null, object? content = null, DialogButton[]? buttons = null, bool canClose = true)
    {
        DialogQueue.Enqueue(new DialogData
        {
            Title = title,
            Message = message,
            Content = content,
            Buttons = buttons is not null ? [..buttons] : [],
            CanClose = canClose
        });
    }
    
    public void Broadcast(BroadcastResponseEntry broadcastResponse)
    {
        BroadcastQueue.Enqueue(new BroadcastData
        {
            Title = broadcastResponse.Title,
            Description = broadcastResponse.Description,
            Timestamp = broadcastResponse.Timestamp.ToLocalTime()
        });
    }
    
    public void HandleException(Exception e)
    {
        var exceptionString = e.ToString();
        Log.Error(exceptionString);

#if RELEASE
        if (SupaBase.IsLoggedIn)
        {
            TaskService.Run(async () => await Api.FortnitePorting.PostError(e));
        }
#endif
        
        Dialog("An unhandled exception has occurred", exceptionString, buttons: [
            new DialogButton
            {
                Text = "Continue",
                IsPrimary = true
            },
            new DialogButton
            {
                Text = "Open Console",
                Action = () => TaskService.Run(async () =>
                {
                    AppWM.OpenSettings();
                    await Task.Delay(250);
                    Navigation.Settings.Open<ConsoleView>();
                })
            },
            new DialogButton
            {
                Text = "Open Logs Folder",
                Action = () => App.LaunchSelected(LogFilePath)
            }
        ]);
    }

    private const int MaxLogEntries = 2500;

    public string[] SnapshotRecentLogs(int tail = 100, string? filter = null)
    {
        lock (_logLock)
        {
            IEnumerable<FPLogEvent> q = LogList.Items;
            if (!string.IsNullOrWhiteSpace(filter))
                q = q.Where(e => e.Message.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                 || e.Level.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase));
            var list = q.ToList();
            var skip = Math.Max(0, list.Count - Math.Clamp(tail, 1, MaxLogEntries));
            return list.Skip(skip)
                .Select(e => $"[{e.Timestamp:HH:mm:ss.fff} {e.Level.ToString()[..3].ToUpperInvariant()}] {e.Message}")
                .ToArray();
        }
    }

    public void Emit(LogEvent logEvent)
    {
        lock (_logLock)
        {
            LogList.Edit(list =>
            {
                list.Add(new FPLogEvent(logEvent));
                if (list.Count > MaxLogEntries)
                    list.RemoveRange(0, list.Count - MaxLogEntries);
            });
        }
    }
}