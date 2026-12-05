using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ChineseChess.App.Views;
using ChineseChess.Core;

namespace ChineseChess.App.ViewModels;

/// <summary>通用回放 ViewModel（复盘 / 我的棋谱复用）。输入只有棋谱，不写死复盘逻辑。</summary>
public sealed partial class ReplayViewModel : ViewModelBase
{
    private readonly ReplayCursor _cursor;
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _timer;

    [ObservableProperty] private BoardRenderState _board = new();
    [ObservableProperty] private int _currentPly;
    [ObservableProperty] private int _maxPly;
    [ObservableProperty] private string _positionText = "";

    public ReplayViewModel(MainViewModel main, GameRecord record)
    {
        _main = main;
        _cursor = new ReplayCursor(record.Moves);
        MaxPly = record.Moves.Count;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Normal, OnTick);
        _cursor.Pause();
        Refresh();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_cursor.CanNext) { _cursor.Pause(); _timer.Stop(); return; }
        _cursor.Next();
        Refresh();
    }

    private void Refresh()
    {
        var board = _cursor.BuildBoard();
        var cells = new sbyte[global::ChineseChess.Core.Board.Size];
        for (var i = 0; i < cells.Length; i++) cells[i] = board[i];
        Board = new BoardRenderState { Cells = cells, IsInteractive = false };
        CurrentPly = _cursor.Ply;
        PositionText = $"第 {_cursor.Ply} 手 / 共 {_cursor.Count} 手";
    }

    [RelayCommand] private void Previous() { _cursor.Previous(); Refresh(); }
    [RelayCommand] private void Next() { _cursor.Next(); Refresh(); }

    [RelayCommand]
    private void TogglePlay()
    {
        if (_cursor.IsPlaying)
        {
            _cursor.Pause();
            _timer.Stop();
        }
        else
        {
            if (!_cursor.CanNext) _cursor.Seek(0);   // 播完后再点播放从头开始
            _cursor.Play();
            _timer.Start();
            Refresh();
        }
    }

    /// <summary>滑块拖动：Seek 到指定半回合并立刻重建棋盘。</summary>
    public void SeekTo(int ply)
    {
        _cursor.Seek(ply);
        Refresh();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // 滑块通过双向绑定写 CurrentPly 时同步游标；Refresh() 自己写 CurrentPly 时值未变，不会递归。
        if (e.PropertyName == nameof(CurrentPly) && _cursor.Ply != CurrentPly)
        {
            _cursor.Seek(CurrentPly);
            var board = _cursor.BuildBoard();
            var cells = new sbyte[global::ChineseChess.Core.Board.Size];
            for (var i = 0; i < cells.Length; i++) cells[i] = board[i];
            Board = new BoardRenderState { Cells = cells, IsInteractive = false };
            PositionText = $"第 {_cursor.Ply} 手 / 共 {_cursor.Count} 手";
        }
    }

    [RelayCommand] private void Back() { _timer.Stop(); _main.ShowHome(); }

    public override void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        base.Dispose();
    }
}
