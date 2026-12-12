using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DesktopStickyNotes;

public sealed partial class PaperWindow
{
    private int _notePresenterGeneration;
    private int _noteDeferredWorkGeneration;
    private Action? _cancelNotePresenterInteractions;
    private Action? _settlePendingNoteBodyRebuild;
    private ContextMenu? _notePreviewContextMenu;
    private bool _noteContentDirty;
    private NoteTools? _noteTools;
    internal void RefreshAttachmentShelf() => _noteTools?.RefreshShelf();
    private bool _liveIsScriptCapsule;

    private int BeginNotePresenterSession()
    {
        CancelNotePresenterDeferredWork();
        _cancelNotePresenterInteractions = null;
        _showNotePreview = null;
        _notePreviewContextMenu = null;
        return ++_notePresenterGeneration;
    }

    private bool IsCurrentNotePresenter(int presenterGeneration, MarkdownTextBox box)
    {
        return presenterGeneration == _notePresenterGeneration &&
            ReferenceEquals(_noteBox, box) &&
            _windowLifecycle == PaperWindowLifecycleState.Alive &&
            !IsClosed;
    }

    private bool IsCurrentNoteDeferredWork(
        int presenterGeneration,
        int deferredWorkGeneration,
        MarkdownTextBox box)
    {
        return deferredWorkGeneration == _noteDeferredWorkGeneration &&
            IsCurrentNotePresenter(presenterGeneration, box);
    }

    // Window lifecycle code calls this before hiding/closing. Settling the structural body swap
    // first leaves a complete body ready for a later Show(), while incrementing the callback
    // generation prevents queued focus/image work from the old interaction from running.
    private void CancelNotePresenterDeferredWork()
    {
        var settleRebuild = _settlePendingNoteBodyRebuild;
        _settlePendingNoteBodyRebuild = null;
        settleRebuild?.Invoke();

        _noteDeferredWorkGeneration++;
        _cancelNotePresenterInteractions?.Invoke();
    }

    public void UpdateMarkdownRenderMode()
    {
        if (_paper.Type == PaperTypes.Note && _noteBox != null)
        {
            var mode = _controller.State.MarkdownRenderMode;
            TraceNoteRender($"UpdateMarkdownRenderMode rebuild mode={mode}");
            RebuildNoteBodyForMarkdownMode();
        }
    }

    public void UpdateImageReferenceTextMode()
    {
        if (_paper.Type == PaperTypes.Note && _noteBox != null)
        {
            _noteBox.SetImageReferenceTextMode(_controller.State.ImageReferenceTextMode);
        }
    }

    private void TraceNoteRender(string message)
    {
#if DEBUG
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "md-render-trace.log");
            var line = $"{DateTime.Now:HH:mm:ss.fff} paper={_paper.Id[..Math.Min(6, _paper.Id.Length)]} {message}{Environment.NewLine}";
            lock (NoteRenderTraceLock)
            {
                System.IO.File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Test-only diagnostics must never affect note interaction.
        }
#endif
    }

    private void RebuildNoteBodyForMarkdownMode()
    {
        if (_paper.Type != PaperTypes.Note)
        {
            return;
        }

        var oldBox = _noteBox;
        var text = oldBox?.PersistentText ?? _paper.Content ?? "";
        var caret = oldBox?.CaretIndex ?? 0;
        var verticalOffset = oldBox?.VerticalOffset ?? 0;
        var horizontalOffset = oldBox?.HorizontalOffset ?? 0;
        _paper.Content = text;
        if (oldBox != null) _paper.TextFormats = oldBox.SaveFormats();
        _noteContentDirty = false;

        TraceNoteRender($"RebuildNoteBody start textLength={text.Length} caret={caret} v={verticalOffset:F1} h={horizontalOffset:F1}");

        var oldBodies = new List<UIElement>();
        if (_noteBodyElement != null)
        {
            oldBodies.Add(_noteBodyElement);
        }
        else
        {
            foreach (UIElement child in _shell.Children)
            {
                if (Grid.GetRow(child) == 1)
                {
                    oldBodies.Add(child);
                }
            }
        }

        var body = BuildNoteBody();
        body.Opacity = 0;
        body.IsHitTestVisible = false;
        Grid.SetRow(body, 1);
        Panel.SetZIndex(body, 1);
        _noteBodyElement = body;
        _shell.Children.Add(body);

        var rebuiltBox = _noteBox;
        if (rebuiltBox == null)
        {
            TraceNoteRender("RebuildNoteBody end: no note box");
            return;
        }

        var presenterGeneration = _notePresenterGeneration;
        var showPreview = _showNotePreview;
        rebuiltBox.CaretIndex = Math.Clamp(caret, 0, rebuiltBox.Text.Length);
        showPreview?.Invoke();
        body.UpdateLayout();

        void RemoveSupersededBodies()
        {
            foreach (var oldBody in oldBodies)
            {
                if (!ReferenceEquals(oldBody, _noteBodyElement))
                {
                    _shell.Children.Remove(oldBody);
                }
            }
        }

        Action? settleRebuild = null;
        settleRebuild = () =>
        {
            RemoveSupersededBodies();
            if (!IsCurrentNotePresenter(presenterGeneration, rebuiltBox))
            {
                return;
            }

            body.Opacity = 1;
            body.IsHitTestVisible = true;
            rebuiltBox.ScrollToHorizontalOffset(horizontalOffset);
            rebuiltBox.ScrollToVerticalOffset(verticalOffset);
            showPreview?.Invoke();
            if (ReferenceEquals(_settlePendingNoteBodyRebuild, settleRebuild))
            {
                _settlePendingNoteBodyRebuild = null;
            }
            TraceNoteRender($"RebuildNoteBody restored caret={rebuiltBox.CaretIndex} v={verticalOffset:F1} h={horizontalOffset:F1}");
        };
        _settlePendingNoteBodyRebuild = settleRebuild;
        var deferredWorkGeneration = _noteDeferredWorkGeneration;

        Dispatcher.BeginInvoke(
            (Action)(() =>
            {
                if (!IsCurrentNoteDeferredWork(
                        presenterGeneration,
                        deferredWorkGeneration,
                        rebuiltBox))
                {
                    RemoveSupersededBodies();
                    return;
                }

                settleRebuild!();
            }),
            System.Windows.Threading.DispatcherPriority.Render);
    }

    private void ExitNoteEditor()
    {
        if (_paper.Type != PaperTypes.Note || _noteBox == null)
        {
            return;
        }

        if (_noteBox.ContextMenu?.IsOpen == true)
        {
            return;
        }

        Keyboard.ClearFocus();
        _showNotePreview?.Invoke();
    }


    private UIElement BuildNoteBody()
    {
        var presenterGeneration = BeginNotePresenterSession();
        var host = new Grid();

        _noteBox = new MarkdownTextBox
        {
            MaxLength = 100000,
            Text = _paper.Content ?? "",
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = TextBrush,
            CaretBrush = TextBrush,
            FontFamily = NoteTypography.FontFamily,
            FontStyle = NoteTypography.FontStyle,
            FontWeight = NoteTypography.FontWeight,
            FontStretch = NoteTypography.FontStretch,
            Language = NoteTypography.Language,
            Margin = NoteTypography.ContentPadding,
            FocusVisualStyle = null
        };
        var box = _noteBox;
        box.LoadFormats(_paper.TextFormats);
        box.FormatChanged += () => { _noteContentDirty = true; _controller.MarkDirty(); };
        box.ImageContextMenuFactory = CreateContextMenu;
        box.SetMarkdownRenderMode(_controller.State.MarkdownRenderMode);
        box.SetImageReferenceTextMode(_controller.State.ImageReferenceTextMode);
        box.SetTextZoom(CurrentTextZoom());
        box.ConfigureNoteImages(_paper.Id, _controller.ImageStore);
        _noteContentDirty = box.Document.TextLength != (_paper.Content?.Length ?? 0);
        _liveIsScriptCapsule = IsScriptCapsuleDocument(box);
        box.ImageImportFailed += ShowNoteImageImportFailure;
        box.PasteRejected += ShowNotePasteRejected;
        // New MarkdownTextBox defaults to rendering images; re-apply hide/collapse/minimize policy.
        SyncNoteImagePresentationState();

        host.Children.Add(box);
        var isPreviewing = false;
        var isEnteringEditorFromPreview = false;
        var isOpeningImagePicker = false;
        var editorEntryGeneration = 0;

        bool IsCurrentPresenter()
        {
            return IsCurrentNotePresenter(presenterGeneration, box);
        }

        _cancelNotePresenterInteractions = () =>
        {
            if (!IsCurrentPresenter())
            {
                return;
            }

            editorEntryGeneration++;
            isEnteringEditorFromPreview = false;
        };

        var editorMenu = CreateContextMenu();
        editorMenu.Items.Add(MenuHeader(Strings.Get("MenuFormat")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuBold"), (_, _) => box.ToggleBold()));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuItalic"), (_, _) => box.ToggleItalic()));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuUnderline"), (_, _) => box.ToggleUnderline()));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuStrikethrough"), (_, _) => box.WrapSelection("~~", "~~")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuHeading"), (_, _) => box.InsertLinePrefix("# ")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuQuote"), (_, _) => box.InsertLinePrefix("> ")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuList"), (_, _) => box.InsertLinePrefix("- ")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuCodeBlock"), (_, _) => box.WrapSelection("```\n", "\n```")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuInsertLink"), (_, _) => box.InsertMarkdownLink()));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuInsertImage"), (_, _) =>
        {
            isOpeningImagePicker = true;
            try
            {
                ShowEditor(focus: false);
                var imagePaths = SelectImagesFromFilePicker();
                if (imagePaths.Length == 0 || !IsCurrentPresenter())
                {
                    return;
                }

                // The modal picker can run deactivation/focus callbacks before returning.
                // Reassert edit mode only after confirming this presenter is still current.
                ShowEditor(focus: false);
                InsertImageFiles(box, imagePaths);
            }
            finally
            {
                isOpeningImagePicker = false;
                ShowEditor();
            }
        }));
        editorMenu.Items.Add(MenuSeparator());
        editorMenu.Items.Add(MenuHeader(Strings.Get("MenuText")));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuCopy"), (_, _) => box.Copy()));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuPaste"), (_, _) => box.Paste()));
        editorMenu.Items.Add(MenuItem(Strings.Get("MenuSelectAll"), (_, _) => box.SelectAll()));

        _notePreviewContextMenu = BuildPaperContextMenu();
        void ShowPreview()
        {
            if (!IsCurrentPresenter())
            {
                return;
            }

            TraceNoteRender($"ShowPreview before isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
            box.SelectionLength = 0;
            box.SetPreviewMode(true);
            box.ContextMenu = _notePreviewContextMenu ??= BuildPaperContextMenu();
            isPreviewing = true;
            // Focus can be cleared by the caller before preview mode is entered. Defer the
            // decision until WPF has finished the current focus transition, then park focus
            // on the active window only when no child control has claimed it. This keeps the
            // window-level ESC handler available without stealing focus from title editing.
            var deferredWorkGeneration = _noteDeferredWorkGeneration;
            Dispatcher.BeginInvoke(
                (Action)(() =>
                {
                    if (!IsCurrentNoteDeferredWork(
                            presenterGeneration,
                            deferredWorkGeneration,
                            box))
                    {
                        return;
                    }

                    if (isPreviewing &&
                        IsActive &&
                        !IsKeyboardFocusWithin &&
                        !IsPaperContextMenuInteractionActive)
                    {
                        Focus();
                    }
                }),
                System.Windows.Threading.DispatcherPriority.Input);
            TraceNoteRender($"ShowPreview after isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
        }

        _showNotePreview = ShowPreview;

        void ShowEditor(bool focus = true)
        {
            if (!IsCurrentPresenter())
            {
                return;
            }

            TraceNoteRender($"ShowEditor before focus={focus} isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
            box.SetPreviewMode(false);
            box.ContextMenu = editorMenu;
            isPreviewing = false;

            if (focus && !box.IsKeyboardFocusWithin)
            {
                box.Focus();
            }
            TraceNoteRender($"ShowEditor after focus={focus} isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode} focused={box.IsKeyboardFocusWithin}");
        }

        void ShowEditorAtPreviewPoint(
            Point previewPoint,
            DependencyObject? originalSource = null)
        {
            if (!IsCurrentPresenter())
            {
                return;
            }

            var entryGeneration = ++editorEntryGeneration;
            TraceNoteRender($"ShowEditorAtPreviewPoint x={previewPoint.X:F1} y={previewPoint.Y:F1}");
            var hasImageCaret = box.TryGetImageCaretFromSource(originalSource, out var caretIndex);
            var hasPreviewPosition = hasImageCaret;
            if (!hasPreviewPosition)
            {
                hasPreviewPosition = box.TryGetCharacterIndexFromPoint(previewPoint, out caretIndex);
            }

            isEnteringEditorFromPreview = true;
            ShowEditor(focus: false);

            if (!box.IsKeyboardFocusWithin)
            {
                box.Focus();
            }

            if (hasImageCaret)
            {
                box.PlaceCaretAfterImage(caretIndex);
            }
            else if (hasPreviewPosition)
            {
                box.CaretIndex = Math.Clamp(caretIndex, 0, box.Text.Length);
                box.SelectionLength = 0;
            }
            TraceNoteRender($"ShowEditorAtPreviewPoint after hasPosition={hasPreviewPosition} caret={box.CaretIndex}");
            var deferredWorkGeneration = _noteDeferredWorkGeneration;
            Dispatcher.BeginInvoke(
                (Action)(() =>
                {
                    if (!IsCurrentNoteDeferredWork(
                            presenterGeneration,
                            deferredWorkGeneration,
                            box) ||
                        entryGeneration != editorEntryGeneration)
                    {
                        return;
                    }

                    isEnteringEditorFromPreview = false;
                    TraceNoteRender($"ShowEditorAtPreviewPoint release focused={box.IsKeyboardFocusWithin} isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
                }),
                System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        bool TryPlaceCaretOnImageForDrop(Point point, DependencyObject? originalSource)
        {
            if (!IsCurrentPresenter())
            {
                return false;
            }

            var hasImageCaret = box.TryGetImageCaretFromSource(originalSource, out var caretIndex);
            if (!hasImageCaret)
            {
                hasImageCaret = box.TryGetImageCaretFromPoint(point, out caretIndex);
            }

            if (!hasImageCaret)
            {
                return false;
            }

            if (!box.IsKeyboardFocusWithin)
            {
                box.Focus();
            }
            box.PlaceCaretAfterImage(caretIndex);

            return true;
        }

        box.AllowDrop = true;
        box.PreviewDragOver += (_, e) =>
        {
            if (!box.CanInsertImagesFromDataObject(e.Data))
            {
                if (!isPreviewing || !MarkdownTextBox.HasTextDropData(e.Data))
                {
                    return;
                }

                e.Effects = MarkdownTextBox.ResolveTextDropEffect(e);
                e.Handled = e.Effects != DragDropEffects.None;
                return;
            }

            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        box.PreviewDrop += (_, e) =>
        {
            if (!box.CanInsertImagesFromDataObject(e.Data))
            {
                if (!MarkdownTextBox.HasTextDropData(e.Data))
                {
                    return;
                }
                if (!box.ValidateTextDrop(e.Data))
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
                if (isPreviewing)
                {
                    ShowEditorAtPreviewPoint(
                        e.GetPosition(box),
                        e.OriginalSource as DependencyObject);
                }
                // AvalonEdit still owns text insertion, move/copy semantics and undo grouping.
                // Leave the actual Drop unhandled after entering edit mode.
                return;
            }

            var point = e.GetPosition(box);
            if (isPreviewing)
            {
                ShowEditorAtPreviewPoint(
                    point,
                    e.OriginalSource as DependencyObject);
            }
            else if (!TryPlaceCaretOnImageForDrop(point, e.OriginalSource as DependencyObject) &&
                     box.TryGetCharacterIndexFromPoint(point, out var dropCaret))
            {
                box.CaretIndex = dropCaret;
                box.Select(dropCaret, 0);
            }

            box.TryInsertImagesFromDataObject(e.Data);
            e.Handled = true;
        };

        static void OpenMarkdownLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // Link opening is optional; the note should never crash because a URL handler failed.
            }
        }

        box.TextChanged += (_, _) =>
        {
            _noteContentDirty = true;
            var wasScriptCapsule = _liveIsScriptCapsule;
            var isScriptCapsule = IsScriptCapsuleDocument(box);
            _liveIsScriptCapsule = isScriptCapsule;
            if (wasScriptCapsule != isScriptCapsule)
            {
                RefreshCapsuleLabel();
                RefreshPaperContextMenus();
                _controller.RefreshTodoRowsForLinkedNote(_paper.Id);
            }
            _controller.MarkDirty();
        };

        box.PreviewKeyDown += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            {
                return;
            }

            if (e.Key == Key.B)
            {
                box.ToggleBold();
                e.Handled = true;
            }
            else if (e.Key == Key.I)
            {
                box.ToggleItalic();
                e.Handled = true;
            }
            else if (e.Key == Key.U)
            {
                box.ToggleUnderline();
                e.Handled = true;
            }
            else if (e.Key == Key.K)
            {
                box.InsertMarkdownLink();
                e.Handled = true;
            }
        };

        box.GotKeyboardFocus += (_, _) =>
        {
            TraceNoteRender($"GotKeyboardFocus isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
        };

        box.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is DependencyObject next && IsDescendantOf(next, box)) return;
            if (e.NewFocus is Button viewButton && ReferenceEquals(viewButton, _noteViewButton)) return;
            if (_noteTools?.FormatMenuOpen == true || e.NewFocus is DependencyObject formatControl && _noteTools?.IsFormatControl(formatControl) == true) return;
            if (box.ContextMenu != null && box.ContextMenu.IsOpen)
            {
                TraceNoteRender("LostKeyboardFocus ignored: context menu open");
                return;
            }
            if (box.IsImageContextMenuOpen)
            {
                TraceNoteRender("LostKeyboardFocus ignored: image context menu open");
                return;
            }
            if (isEnteringEditorFromPreview)
            {
                TraceNoteRender($"LostKeyboardFocus ignored: entering editor isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
                return;
            }
            if (isOpeningImagePicker)
            {
                TraceNoteRender("LostKeyboardFocus ignored: image picker open");
                return;
            }
            TraceNoteRender($"LostKeyboardFocus isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
            ShowPreview();
        };

        box.ImageContextMenuClosed += () =>
        {
            // The image menu steals keyboard focus while open. WPF restores focus
            // asynchronously after Closed, so defer the decision: if focus hasn't
            // come back but the window is still active (menu item clicked / Esc),
            // hand focus back to the editor; only fall back to preview when the
            // user actually left the window.
            var deferredWorkGeneration = _noteDeferredWorkGeneration;
            Dispatcher.BeginInvoke(
                (Action)(() =>
                {
                    if (!IsCurrentNoteDeferredWork(
                            presenterGeneration,
                            deferredWorkGeneration,
                            box))
                    {
                        return;
                    }

                    if (isPreviewing || box.IsKeyboardFocusWithin)
                    {
                        return;
                    }
                    if (IsActive)
                    {
                        TraceNoteRender("ImageContextMenuClosed: refocus editor");
                        box.Focus();
                    }
                    else
                    {
                        TraceNoteRender("ImageContextMenuClosed: window inactive -> ShowPreview");
                        ShowPreview();
                    }
                }),
                System.Windows.Threading.DispatcherPriority.Background);
        };

        MouseButtonEventHandler noteMouseDown = (_, e) =>
        {
            if (IsScrollBarInteractionSource(e.OriginalSource as DependencyObject, box))
            {
                TraceNoteRender($"PreviewMouseLeftButtonDown ignored: scrollbar isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode}");
                return;
            }

            var textViewPoint = e.GetPosition(box.TextArea.TextView);
            var point = e.GetPosition(box);
            var originalSource = e.OriginalSource as DependencyObject;
            if (box.TryGetImageReferenceFromSource(originalSource, out var imageOffset, out var imageId) ||
                box.TryGetImageReferenceFromPoint(point, out imageOffset, out imageId))
            {
                if (e.ClickCount == 2) _noteTools?.OpenImage(imageId);
                else _noteTools?.PreviewImage(imageOffset, imageId);
                e.Handled = true;
                return;
            }
            TraceNoteRender($"PreviewMouseLeftButtonDown isPreviewing={isPreviewing} boxPreview={box.IsPreviewMode} handled={e.Handled}");
            if (!isPreviewing)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                    box.TryGetOpenableLinkFromTextViewPoint(textViewPoint, out var editUrl))
                {
                    OpenMarkdownLink(editUrl);
                    e.Handled = true;
                }
                return;
            }

            if (box.TryGetOpenableLinkFromTextViewPoint(textViewPoint, out var url))
            {
                OpenMarkdownLink(url);
                e.Handled = true;
                return;
            }

            ShowEditorAtPreviewPoint(point, originalSource);
            e.Handled = true;
        };
        box.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, noteMouseDown, true);
        box.MouseMove += (sender, e) =>
        {
            if (!isPreviewing &&
                (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            {
                box.SetInteractionCursor(Cursors.IBeam);
                return;
            }

            var isOverLink = box.TryGetOpenableLinkFromTextViewPointFast(e.GetPosition(box.TextArea.TextView), out _);
            if (isPreviewing)
            {
                box.SetInteractionCursor(isOverLink ? Cursors.Hand : Cursors.Arrow);
            }
            else
            {
                box.SetInteractionCursor(isOverLink ? Cursors.Hand : Cursors.IBeam);
            }
        };

        box.MouseLeave += (_, _) =>
        {
            box.SetInteractionCursor(isPreviewing ? Cursors.Arrow : Cursors.IBeam);
        };

        editorMenu.Closed += (_, _) =>
        {
            if (!isOpeningImagePicker &&
                !isPreviewing &&
                !box.IsFocused &&
                !box.IsKeyboardFocusWithin)
            {
                ShowPreview();
            }
        };

        if (box.IsFocused || string.IsNullOrEmpty(box.Text))
        {
            ShowEditor();
        }
        else
        {
            ShowPreview();
        }

        return _noteTools = new NoteTools(this, _controller, _paper, box, host, () => ShowEditor(focus: false));
    }

    private string[] SelectImagesFromFilePicker()
    {
        var dialog = new OpenFileDialog
        {
            Filter = Strings.Get("ImageFileDialogFilter"),
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return Array.Empty<string>();
        }

        return dialog.FileNames;
    }

    private void InsertImageFiles(MarkdownTextBox box, IEnumerable<string> paths)
    {
        try
        {
            box.InsertImagesFromFiles(paths);
        }
        catch (Exception ex)
        {
            ShowNoteImageImportFailure(ex);
        }
    }

    private void ShowNoteImageImportFailure(Exception ex)
    {
        PaperNoticeDialog.Show(
            this,
            Strings.Get("ImageImportFailureTitle"),
            Strings.Format("ImageImportFailureMessage", ex.Message));
    }

    private void ShowNotePasteRejected()
    {
        PaperNoticeDialog.Show(
            this,
            Strings.Get("NotePasteRejectedTitle"),
            Strings.Get("NotePasteRejectedMessage"));
    }


    public void UpdateTextZoom()
    {
        if (_paper.Type != PaperTypes.Note)
        {
            return;
        }

        var zoom = CurrentTextZoom();
        _noteBox?.SetTextZoom(zoom);
        _noteTools?.UpdateTextZoom(zoom);
    }

    private double CurrentTextZoom()
    {
        return PaperLayoutDefaults.NormalizeNoteTextZoom(_paper.TextZoom);
    }

    private void OnWindowPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_paper.Type != PaperTypes.Note || _noteTools?.IsMouseOverImagePreview == true)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
        {
            return;
        }

        _controller.SetPaperTextZoom(_paper, CurrentTextZoom() + Math.Sign(e.Delta) * PaperLayoutDefaults.NoteTextZoomStep);
        e.Handled = true;
    }

    private void OpenMarkdownInDefaultEditor()
    {
        if (_paper.Type != PaperTypes.Note)
        {
            return;
        }

        try
        {
            var path = WriteExternalMarkdownFile();
            OpenExternalNoteFile(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Strings.Format("OpenMarkdownFailureMessage", CurrentExternalMarkdownExtension(), ex.Message),
                Strings.Get("OpenMarkdownFailureTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static void OpenExternalNoteFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155) // ERROR_NO_ASSOCIATION only
        {
            var startInfo = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
            startInfo.ArgumentList.Add(path);
            Process.Start(startInfo);
        }
    }

    public void UpdateExternalMarkdownExtension()
    {
        if (_openMarkdownButton != null)
        {
            _openMarkdownButton.Content = ExternalOpenButtonLabel();
            _openMarkdownButton.ToolTip = OpenMarkdownEditorToolTip();
            _openMarkdownButton.Visibility = _controller.State.ShowTopBarExternalOpenButton ? Visibility.Visible : Visibility.Collapsed;
        }
    }


    private string OpenMarkdownEditorToolTip()
    {
        return Strings.Format("ToolTipOpenMarkdownEditor", CurrentExternalMarkdownExtension());
    }

    private string ExternalOpenButtonLabel()
    {
        var extension = CurrentExternalMarkdownExtension().TrimStart('.');
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ExternalMarkdownFileExtensions.Default.TrimStart('.');
        }

        return extension.Length > 2
            ? extension[..2].ToUpperInvariant()
            : extension.ToUpperInvariant();
    }

    private string CurrentExternalMarkdownExtension()
    {
        return ExternalMarkdownFileExtensions.Normalize(_controller.State.ExternalMarkdownExtension);
    }

    private string WriteExternalMarkdownFile()
    {
        CommitPendingNoteContent();
        var directory = Path.Combine(Path.GetTempPath(), "DesktopStickyNotes");
        Directory.CreateDirectory(directory);

        var fileStem = ExternalMarkdownFileStem();
        var path = Path.Combine(directory, fileStem + CurrentExternalMarkdownExtension());
        var text = _paper.Content ?? "";
        text = _controller.ImageStore.ConvertMarkdownForExternalEditor(
            _paper.Id,
            text,
            Path.Combine(directory, fileStem + "-images"),
            directory);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private string ExternalMarkdownFileStem()
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(_paper.Id ?? ""));
        return "paper-" + Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
    }

    private string CapsuleIconText()
    {
        if (IsScriptCapsule())
        {
            return "⚡";
        }

        return _paper.Type == PaperTypes.Note ? "✎" : "✓";
    }

    private double CapsuleIconFontSizeForCurrentPaper()
    {
        return IsScriptCapsule() ? AppTypography.Scale(15) : CapsuleIconFontSize;
    }

    private bool IsScriptCapsule()
    {
        return IsCurrentScriptCapsule();
    }

    internal bool IsCurrentScriptCapsule()
    {
        if (_paper.Type != PaperTypes.Note)
        {
            return false;
        }

        return _noteBox != null
            ? _liveIsScriptCapsule
            : ScriptRuntime.IsScriptCapsuleContent(_paper.Content);
    }

    internal bool IsCurrentNoteEmpty()
    {
        if (_paper.Type != PaperTypes.Note)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(_noteBox?.PersistentText ?? _paper.Content);
    }

    private void ActivateFromCollapsedCapsule()
    {
        if (TryRunScriptCapsule())
        {
            return;
        }

        SetCollapsedState(false, activateOnExpand: true);
    }

    private void OpenCapsuleForEditing()
    {
        if (_paper.IsCollapsed)
        {
            if (HasDeepCapsuleSlotPlacement)
            {
                ShowMainWindowForDeepCapsuleActivation();
                SetCollapsedState(false, alignExpandedToDockedEdge: true, activateOnExpand: true);
            }
            else
            {
                SetCollapsedState(false, activateOnExpand: true);
            }

            return;
        }

        EnsureExpandedSurfaceGeometry(alignToDockedEdge: HasDeepCapsuleSlotPlacement);
        _controller.BringPaperToFront(_paper);
    }

    internal bool TryRunScriptCapsule()
    {
        if (_windowLifecycle != PaperWindowLifecycleState.Alive)
        {
            return IsCurrentScriptCapsule();
        }

        CommitPendingNoteContent();
        return _controller.Scripts.TryRun(_paper, ShowScriptCapsuleFailure);
    }

    private static bool IsScriptCapsuleDocument(MarkdownTextBox box)
    {
        if (box.Document.TextLength <= 0)
        {
            return false;
        }

        var firstLine = box.Document.GetLineByNumber(1);
        return ScriptRuntime.IsScriptCapsuleContent(box.Document.GetText(firstLine));
    }

    private void ShowScriptCapsuleFailure(string message)
    {
        if (!_controller.IsRunning ||
            _windowLifecycle != PaperWindowLifecycleState.Alive || IsClosed || !_paper.IsVisible)
        {
            return;
        }

        MessageBox.Show(
            message,
            Strings.Get("ScriptCapsuleFailureTitle"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }
}
