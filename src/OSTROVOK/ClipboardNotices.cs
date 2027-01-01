using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OSTROVOK.Services;

namespace OSTROVOK;

public partial class MainWindow
{
    private readonly TranslationService translator = new();
    private readonly ClipboardTranslationGate translationGate = new();
    private bool UseLiveClipboard => !IsolatedMode || (App.ReplayPreview && !demonstration);
    private readonly DoubleCopyHook doubleCopyHook = new();
    private bool doubleCopyPending;
    private int doubleCopyRevision;
    private bool? lastAutoPasteSucceeded;
    private string? verificationClipboardText;
    private readonly DispatcherTimer clipboardNoticeTimer = new();
    private CancellationTokenSource? translationCancellation;
    private ClipboardEntry? noticeEntry;
    private bool clipboardNoticeActive;
    private int lastNonClipboardTab;
    private int? clipboardReturnTab;
    private bool navigatingForClipboard;

    private void InitializeClipboardNotices()
    {
        clipboardNoticeTimer.Tick += DismissClipboardNotice;
        MouseEnter += (_, _) => UpdateTranslationHover(UseLiveClipboard);
        MouseLeave += (_, _) => UpdateTranslationHover(false);
        doubleCopyHook.DoubleCopied += TranslateDoubleCopied;
    }
    private bool translationHeld;
    private long clipboardDeadline;

    private void StartClipboardCountdown(int seconds)
    {
        clipboardNoticeTimer.Stop();
        translationHeld = false;
        clipboardNoticeTimer.Interval = TimeSpan.FromSeconds(seconds);
        clipboardDeadline = Environment.TickCount64 + seconds * 1000L;
        clipboardNoticeTimer.Start();
    }

    private void UpdateTranslationHover(bool over)
    {
        bool hold = over && clipboardNoticeActive && noticeEntry?.Translation.Length > 0;
        if (hold == translationHeld) return;
        translationHeld = hold;
        if (hold)
        {
            clipboardNoticeTimer.Stop();
            clipboardNoticeTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, clipboardDeadline - Environment.TickCount64));
        }
        else if (clipboardNoticeActive)
        {
            clipboardDeadline = Environment.TickCount64 + (long)clipboardNoticeTimer.Interval.TotalMilliseconds;
            clipboardNoticeTimer.Start();
        }
        if (expanded || telegramNoticeActive || DeviceNoticeVisible || UpdateNoticeActive || OfferVisible) return;
        foreach (var clock in new[] { noticeLifetimeClock, noticeLifetimeFadeClock })
        {
            if (hold) clock?.Controller?.Pause();
            else clock?.Controller?.Resume();
        }
    }

    private ClipboardEntry AddClipboardText(string text)
    {
        lastClipboard = text;
        var duplicate = clipboard.FirstOrDefault(x => x.Text == text);
        if (duplicate != null) clipboard.Remove(duplicate);
        var entry = new ClipboardEntry { Text = text };
        clipboard.Insert(0, entry); while (clipboard.Count > 50) clipboard.RemoveAt(clipboard.Count - 1);
        ClipboardHint.Text = $"Записей: {clipboard.Count}. Двойной щелчок — скопировать.";
        return entry;
    }
    private async void TranslateDoubleCopied(DoubleCopyRequest request)
    {
        if (closing || !settings.ClipboardEnabled) return;
        int revision = ++doubleCopyRevision;
        lastAutoPasteSucceeded = null;
        doubleCopyPending = true; StopClipboardTranslation();
        try
        {
            await Task.Delay(160);
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (closing || !settings.ClipboardEnabled || revision != doubleCopyRevision || DoubleCopyHook.ForegroundWindow() != request.Window) return;
                try
                {
                    if (DoubleCopyHook.ClipboardSequence() == request.BeforeFirstCopy || System.Windows.Clipboard.ContainsFileDropList() || !System.Windows.Clipboard.ContainsText()) return;
                    string text = System.Windows.Clipboard.GetText();
                    if (text.Length == 0 || text.Length > 65536) return;
                    string? target = DoubleCopyGesture.OppositeLanguage(text);
                    if (target == null)
                    {
                        ShowClipboardNotice(AddClipboardText(text), "Перевод недоступен", text.Length > 4000 ? "Для перевода скопируйте до 4 000 символов." : "Скопируйте русский или английский текст.", 5);
                        return;
                    }
                    StopClipboardTranslation(); translationGate.Reset(); copiedNoticeFiles = [];
                    var entry = AddClipboardText(text); noticeEntry = entry;
                    var pasteTarget = settings.AutoPasteDoubleCopy ? await ClipboardPasteTarget.CaptureAsync(request.Window, text) : null;
                    if (settings.AutoPasteDoubleCopy && pasteTarget == null) lastAutoPasteSucceeded = false;
                    if (closing || revision != doubleCopyRevision || !ReferenceEquals(noticeEntry, entry) || !settings.ClipboardEnabled) return;
                    entry.TranslationState = target == "en" ? "Переводим на английский…" : "Переводим на русский…";
                    ShowClipboardNotice(entry, entry.TranslationState, text, 45, busy: true);
                    translationCancellation = new CancellationTokenSource();
                    doubleCopyPending = false;
                    await TranslateClipboardAsync(entry, translationCancellation.Token, target, copyResult: true, pasteTarget: pasteTarget);
                    return;
                }
                catch (System.Runtime.InteropServices.ExternalException) { await Task.Delay(80); }
            }
        }
        finally { if (revision == doubleCopyRevision) doubleCopyPending = false; }
    }

    private void HandleCopiedText(ClipboardEntry entry)
    {
        copiedNoticeFiles = [];
        StopClipboardTranslation(); noticeEntry = entry;
        if (doubleCopyPending) { ShowClipboardNotice(entry, "Текст скопирован", entry.Text, 5); return; }
        string? target = translationGate.SelectTarget(entry.Text, settings.AutoTranslateClipboard && !App.ReplayPreview);
        bool translate = target != null;
        entry.TranslationState = translate ? target == "en" ? "Переводим на английский…" : "Переводим на русский…" : entry.Text.Length > 4000 && settings.AutoTranslateClipboard ? "Перевод доступен для текста до 4 000 символов" : "";
        ShowClipboardNotice(entry, "Текст скопирован", entry.Text, 5);
        if (translate)
        {
            translationCancellation = new CancellationTokenSource();
            _ = TranslateClipboardAsync(entry, translationCancellation.Token, target!);
        }
    }

    private async Task TranslateClipboardAsync(ClipboardEntry entry, CancellationToken token, string target = "ru", bool copyResult = false, ClipboardPasteTarget? pasteTarget = null)
    {
        try
        {
            await Task.Delay(400, token);
            if (ReferenceEquals(noticeEntry, entry)) ShowClipboardNotice(entry, target == "en" ? "Переводим на английский…" : "Переводим на русский…", entry.Text, 45, busy: true);
            var result = await translator.TranslateAsync(entry.Text, token, target);
            if (closing || token.IsCancellationRequested || (!copyResult && !settings.AutoTranslateClipboard) || !settings.ClipboardEnabled) return;
            if (result.Language == target) { entry.TranslationState = ""; ShowClipboardNotice(entry, "Текст скопирован", entry.Text, 5); return; }
            entry.Translation = result.Text; entry.TranslationState = (target == "en" ? "Перевод на английский · " : "Перевод на русский · ") + result.Provider;
            if (target == "ru" && !copyResult) translationGate.Complete(target, result.Language);
            if (ReferenceEquals(noticeEntry, entry))
            {
                if (copyResult) await CopyTranslationResultAsync(entry, token, target, pasteTarget);
                else
                {
                    if (target == "en") translationGate.Reset();
                    ShowClipboardNotice(entry, target == "en" ? "Перевод на английский" : "Перевод на русский", result.Text, 5);
                }
            }
        }
        catch (OperationCanceledException) { if (!token.IsCancellationRequested) TranslationFailed(entry, "Сервис не ответил вовремя. Исходный текст сохранён."); }
        catch (TranslationUnavailableException ex) { if (!token.IsCancellationRequested) TranslationFailed(entry, ex.Message); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
        { if (!token.IsCancellationRequested) TranslationFailed(entry); }
    }

    private async Task CopyTranslationResultAsync(ClipboardEntry entry, CancellationToken token, string target = "en", ClipboardPasteTarget? pasteTarget = null)
    {
        string language = target == "en" ? "английский" : "русский";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(noticeEntry, entry) || closing) return;
            try
            {
                string current = UseLiveClipboard ? System.Windows.Clipboard.GetText() : verificationClipboardText ?? "";
                if (current != entry.Text)
                {
                    ShowClipboardNotice(entry, "Перевод на " + language + " готов", "Буфер уже изменён. Перевод доступен в истории.", 5); return;
                }
                string previous = lastClipboard; lastClipboard = entry.Translation;
                try
                {
                    if (!UseLiveClipboard) verificationClipboardText = entry.Translation;
                    else System.Windows.Clipboard.SetText(entry.Translation);
                }
                catch { lastClipboard = previous; throw; }
                translationGate.Reset();
                bool pasted = pasteTarget != null && settings.AutoPasteDoubleCopy && UseLiveClipboard && await pasteTarget.TryPasteAsync(entry.Translation, token);
                if (pasteTarget != null && settings.AutoPasteDoubleCopy) lastAutoPasteSucceeded = pasted;
                ShowClipboardNotice(entry, "На " + language + (pasted ? " · вставлено" : " · скопировано"), entry.Translation, 5); return;
            }
            catch (System.Runtime.InteropServices.ExternalException) { await Task.Delay(80, token); }
        }
        entry.TranslationState += " · буфер занят";
        ShowClipboardNotice(entry, "Перевод на " + language + " готов", "Буфер занят. Скопируйте перевод из истории.", 7);
    }

    private void TranslationFailed(ClipboardEntry entry, string reason = "Перевод недоступен. Исходный текст сохранён.")
    {
        if (closing) return;
        entry.TranslationState = reason;
        if (ReferenceEquals(noticeEntry, entry)) ShowClipboardNotice(entry, "Не удалось перевести", reason, 7);
    }

    private void ShowClipboardNotice(ClipboardEntry entry, string title, string text, int seconds, bool busy = false)
    {
        if (!settings.ClipboardNotifications && !ReferenceEquals(entry, replayNotice)) return;
        noticeEntry = entry; clipboardNoticeActive = true;
        noticeLifetimeGeneration++;
        if (entry.Translation.Length > 0 && Navigation.SelectedIndex == 2 && clipboardReturnTab == null) clipboardReturnTab = lastNonClipboardTab;
        ClipboardNoticeTitle.Text = title; ClipboardNoticeText.Text = text.Length > 1200 ? text[..1200] + "…" : text;
        CompactNotice.Text = entry.Translation.Length > 0 ? "Перевод: " + entry.Translation.Replace('\n', ' ') : title;
        CompactNotice.ToolTip = ClipboardNoticeText.Text;
        CopyNoticeTranslation.Visibility = entry.Translation.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StartClipboardCountdown(seconds);
        AnimateClipboardNotice(busy, entry.Translation.Length > 0);
        UpdateClipboardNoticeVisibility();
        UpdateTranslationHover(IsMouseOver && UseLiveClipboard);
    }

    private void AnimateClipboardNotice(bool busy, bool translated)
    {
        StopNoticeIndicator();
        string path = busy ? "M 12,2 A 10,10 0 1 1 2,12" : translated ? "M 2,5 L 15,5 M 8,2 L 8,5 M 5,5 C 5,11 9,15 14,17 M 12,5 C 12,11 8,15 2,17 M 14,22 L 19,10 L 24,22 M 16,18 L 22,18" : "M 7,7 L 21,7 L 21,23 L 7,23 Z M 4,17 L 2,17 L 2,2 L 16,2 L 16,4";
        foreach (var icon in new[] { CompactNoticeIcon, ClipboardNoticeIcon })
        {
            icon.Data = Geometry.Parse(replayNotice != null && ReferenceEquals(noticeEntry, replayNotice) ? ReplayIcon : path);
            if (busy)
            {
                var rotation = new RotateTransform(); icon.RenderTransform = rotation;
                if (Motion.Enabled) rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850)) { RepeatBehavior = RepeatBehavior.Forever });
            }
            else Motion.Pop(icon, .68, 460);
        }
        Motion.Enter(CompactNotice, 5, 220);
        Motion.Enter(ClipboardNoticeText, 5, 220);
    }

    private void StopNoticeIndicator()
    {
        foreach (var icon in new[] { CompactNoticeIcon, ClipboardNoticeIcon, CompactCardIcon })
        {
            if (icon.RenderTransform is RotateTransform rotation) rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            icon.RenderTransform = Transform.Identity;
        }
    }

    private void UpdateClipboardNoticeVisibility(bool resizeShell = true)
    {
        if (CompactNotice == null) return;
        UpdateCompactNotification(resizeShell);
        bool active = clipboardNoticeActive && settings.ClipboardNotifications && !telegramNoticeActive;
        CompactNoticeHost.Visibility = active && !expanded ? Visibility.Visible : Visibility.Collapsed;
        CompactTrack.Visibility = !expanded && !active && !telegramNoticeActive ? Visibility.Visible : Visibility.Collapsed;
        SetExpandedNoticeVisible(ClipboardNotice,active&&expanded);
        UpdateTelegramNoticeVisibility();
    }

    private void DismissClipboardNotice(object? sender, EventArgs e)
    {
        translationHeld = false; clipboardNoticeTimer.Stop(); clipboardNoticeActive = false; StopNoticeIndicator(); UpdateClipboardNoticeVisibility();
        int? returnTab = clipboardReturnTab; clipboardReturnTab = null;
        if (!closing && returnTab is int tab && Navigation.SelectedIndex == 2) Navigation.SelectedIndex = tab;
    }

    private void OpenClipboardNotice(object sender, MouseButtonEventArgs e)
    {
        if (clipboardNoticeActive && replayNotice != null && ReferenceEquals(noticeEntry, replayNotice))
        {
            string? clip = replayNoticeClip;
            DismissClipboardNotice(this, EventArgs.Empty);
            if (clip != null && File.Exists(clip) && screenReplay != null)
                new ReplayClipWindow(this, screenReplay, clip).Show();
            else ShowReplayMenu();
            e.Handled = true;
            return;
        }
        if (clipboardNoticeActive && copiedNoticeFiles.Length > 0) { SetExpanded(true); Navigation.SelectedIndex = 1; e.Handled = true; return; }
        clipboardReturnTab ??= Navigation.SelectedIndex == 2 ? lastNonClipboardTab : Navigation.SelectedIndex;
        navigatingForClipboard = true;
        try { SetExpanded(true); Navigation.SelectedIndex = 2; }
        finally { navigatingForClipboard = false; }
        if (noticeEntry?.Translation.Length > 0) { StartClipboardCountdown(5); UpdateTranslationHover(IsMouseOver && UseLiveClipboard); }
        e.Handled = true;
    }

    private void CopyCurrentTranslation(object sender, RoutedEventArgs e) => CopyTranslation(noticeEntry);
    private void CopySelectedTranslation(object sender, RoutedEventArgs e) => CopyTranslation(ClipboardList.SelectedItem as ClipboardEntry);
    private void CopyTranslation(ClipboardEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(entry?.Translation)) return;
        try { lastClipboard = entry.Translation; System.Windows.Clipboard.SetText(entry.Translation); ShowClipboardNotice(entry, "Перевод скопирован", entry.Translation, 5); }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "Буфер занят. Повторите копирование."; }
    }

    private void StopClipboardTranslation()
    {
        if (noticeEntry?.TranslationState.StartsWith("Переводим на ", StringComparison.Ordinal) == true) noticeEntry.TranslationState = "Перевод отменён";
        StopNoticeIndicator();
        translationCancellation?.Cancel(); translationCancellation?.Dispose(); translationCancellation = null;
    }
}
