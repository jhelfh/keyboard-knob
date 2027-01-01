using System.Globalization;

namespace KeyboardKnob;

public enum UiLanguage { English, Russian }

internal enum TextId
{
    Title, Header, Subtitle, SignalMap, CaptureHint, TargetSection, TargetPlaceholder, Refresh, TargetHint,
    ActionSection, ActionHint, Save, Capture, Waiting, Unbound, Press, TurnLeft, TurnRight,
    Previous, PlayPause, Next, VolumeDown, Mute, VolumeUp, Media, Offline,
    Ready, NoSignal, InputError, ProfileError, LanguageError, InputUnavailable, WaitFor, CaptureReadOnly,
    CaptureTimeout, FocusLost, Cancelled, CaptureIdle, Captured, DeviceInput, DeviceUnknown, CapturedStatus,
    Seen, UnsupportedKey, Duplicate, TargetListError, SelectedTarget, Saved, SaveError, ActionError,
    NoTarget, NoStream, AudioUpdated, NoMedia, Ambiguous, Unavailable, Declined, ActionSent,
    BackgroundOn, BackgroundConsumer, BackgroundPaused, BackgroundCalibrating, BackgroundIncomplete, BackgroundUnsupported,
    BackgroundConflict, BackgroundError, BackgroundExited, TrayOpen, TrayPause, TrayResume, TrayExit,
    GestureSection, GestureHint, SingleClick, DoubleClick, LongClick, NoAction, RunFile, ConfigureFile,
    FileTitle, FilePath, FileArguments, FileHint, BrowseFile, ConfirmFile, CancelFile, InvalidFile, ConfigureBeforeSave, ActionSelected,
    DataFolder, DataFolderError, DataFolderOpened,
    PresetPlaceholder, PresetUse, PresetHint, PresetApplied, PresetMusic, PresetMusicMute, PresetVolume,
    PresetMusicDetails, PresetMusicMuteDetails, PresetVolumeDetails,
    PresetPersonal, PresetSaveNew, PresetUpdate, PresetDelete, PresetName, PresetNameInvalid, PresetNameConflict,
    PresetSaved, PresetUpdated, PresetRemoved, PresetError, PresetConfirmRemove, PresetConfirmUpdate, PresetPersonalDetails,
    TestGesture, TestNeedsTarget, TestNoAction, CustomStarted, TestCustomTitle, TestCustomConfirm,
    KeyMute, KeyVolumeDown, KeyVolumeUp, KeyNext, KeyPrevious, KeyPlay,
    Theme, ThemeTerminal, ThemeGraphite, ThemeLight, ThemeAmber, ThemeSakura, ThemeAccent,
    ThemeFont, ThemeFontDefault, ThemeDefaultAccent, ThemeApply, ThemeReset, ThemeError, ThemeSaved
}

internal sealed record UiMessage(TextId Id, params object?[] Arguments);

internal sealed class Locale(UiLanguage language)
{
    public UiLanguage Language { get; } = language;

    public string Get(TextId id, params object?[] args) => Format(new UiMessage(id, args));

    public string Format(UiMessage message)
    {
        var (en, ru) = Strings[message.Id];
        var template = Language == UiLanguage.Russian ? ru : en;
        if (message.Arguments.Length == 0) return template;
        var args = message.Arguments.Select(a => a switch
        {
            Gesture gesture => Get(GestureId(gesture)),
            MediaAction action => Get(ActionId(action)),
            KnobSignal signal => Signal(signal),
            TextId nested => Get(nested),
            _ => a
        }).ToArray();
        return string.Format(CultureInfo.GetCultureInfo(Language == UiLanguage.Russian ? "ru-RU" : "en-US"), template, args);
    }

    public static TextId GestureId(Gesture gesture) => gesture switch
    {
        Gesture.Press => TextId.Press, Gesture.Counterclockwise => TextId.TurnLeft, _ => TextId.TurnRight
    };

    public static TextId ActionId(MediaAction action) => action switch
    {
        MediaAction.Previous => TextId.Previous, MediaAction.PlayPause => TextId.PlayPause, MediaAction.Next => TextId.Next,
        MediaAction.VolumeDown => TextId.VolumeDown, MediaAction.Mute => TextId.Mute, _ => TextId.VolumeUp
    };

    public static TextId KnobGestureId(KnobGesture gesture) => gesture switch
    {
        KnobGesture.SinglePress => TextId.SingleClick, KnobGesture.DoublePress => TextId.DoubleClick,
        KnobGesture.LongPress => TextId.LongClick, KnobGesture.TurnLeft => TextId.TurnLeft, _ => TextId.TurnRight
    };

    public static TextId BindingId(ActionKind kind) => kind switch
    {
        ActionKind.None => TextId.NoAction, ActionKind.RunFile => TextId.RunFile, ActionKind.Previous => TextId.Previous,
        ActionKind.Next => TextId.Next, ActionKind.PlayPause => TextId.PlayPause, ActionKind.Mute => TextId.Mute,
        ActionKind.VolumeDown => TextId.VolumeDown, _ => TextId.VolumeUp
    };

    public string Signal(KnobSignal signal) => signal.VirtualKey switch
    {
        0xAD => Get(TextId.KeyMute), 0xAE => Get(TextId.KeyVolumeDown), 0xAF => Get(TextId.KeyVolumeUp),
        0xB0 => Get(TextId.KeyNext), 0xB1 => Get(TextId.KeyPrevious), 0xB3 => Get(TextId.KeyPlay),
        _ => signal.Label
    };

    public static void Validate()
    {
        if (Enum.GetValues<TextId>().Any(id => !Strings.ContainsKey(id)))
            throw new InvalidOperationException("Missing localized text.");
    }

    private static readonly Dictionary<TextId, (string En, string Ru)> Strings = new()
    {
        [TextId.BackgroundConsumer] = ("BACKGROUND ON / {0} / Windows may also apply the original media action",
            "ФОН ВКЛ / {0} / Windows может также выполнить штатную медиакоманду"),
        [TextId.Theme] = ("Theme", "Тема"),
        [TextId.ThemeTerminal] = ("Terminal Green", "Зелёный терминал"),
        [TextId.ThemeGraphite] = ("Graphite (dark)", "Графит (тёмная)"),
        [TextId.ThemeLight] = ("Light", "Светлая"),
        [TextId.ThemeAmber] = ("Amber Terminal", "Янтарный терминал"),
        [TextId.ThemeSakura] = ("Sakura (light pink)", "Сакура (светло-розовая)"),
        [TextId.ThemeAccent] = ("Accent color", "Цвет акцента"),
        [TextId.ThemeFont] = ("Interface font", "Шрифт интерфейса"),
        [TextId.ThemeFontDefault] = ("Theme default", "Шрифт темы"),
        [TextId.ThemeDefaultAccent] = ("Use theme color", "Цвет темы"),
        [TextId.ThemeApply] = ("Apply", "Применить"),
        [TextId.ThemeReset] = ("Reset", "Сбросить"),
        [TextId.ThemeError] = ("THEME SETTINGS ERROR: {0}", "ОШИБКА НАСТРОЕК ТЕМЫ: {0}"),
        [TextId.ThemeSaved] = ("Theme saved.", "Тема сохранена."),
        [TextId.Title] = ("KEYBOARD KNOB // CONFIGURATOR", "KEYBOARD KNOB // НАСТРОЙКА"),
        [TextId.Header] = ("+--[ INPUT DEVICE INTERFACE ]-----------+", "+--[ ИНТЕРФЕЙС УСТРОЙСТВА ВВОДА ]------+"),
        [TextId.Subtitle] = ("CALIBRATION CONSOLE / LOCAL PROFILE / TEST MODE", "КАЛИБРОВКА / ЛОКАЛЬНЫЙ ПРОФИЛЬ / РЕЖИМ ТЕСТА"),
        [TextId.SignalMap] = ("[01 / SIGNAL MAP]", "[01 / СИГНАЛЫ КРУТИЛКИ]"),
        [TextId.CaptureHint] = ("Capture one row at a time, then press or turn the knob.", "Нажми «Записать» в нужной строке, затем нажми или поверни крутилку."),
        [TextId.TargetSection] = ("[02 / TARGET APP]", "[02 / ЦЕЛЕВОЕ ПРИЛОЖЕНИЕ]"),
        [TextId.TargetPlaceholder] = ("SELECT A RUNNING APP", "ВЫБРАТЬ ЗАПУЩЕННОЕ ПРИЛОЖЕНИЕ"),
        [TextId.Refresh] = ("[ REFRESH ]", "[ ОБНОВИТЬ ]"),
        [TextId.TargetHint] = ("Commands go only to this app, not the focused window.", "Команды идут только в выбранное приложение, независимо от активного окна."),
        [TextId.ActionSection] = ("[04 / ACTION TEST]", "[04 / ПРОВЕРКА ДЕЙСТВИЙ]"),
        [TextId.ActionHint] = ("Capture and input preview do not fire actions from this window.", "При записи и просмотре сигнала это окно не выполняет действие."),
        [TextId.Save] = ("[ SAVE PROFILE ]", "[ СОХРАНИТЬ ПРОФИЛЬ ]"),
        [TextId.Capture] = ("[ CAPTURE ]", "[ ЗАПИСАТЬ ]"),
        [TextId.Waiting] = ("[ WAITING ]", "[ ОЖИДАНИЕ ]"),
        [TextId.Unbound] = ("[ UNBOUND ]", "[ НЕ НАЗНАЧЕНО ]"),
        [TextId.Press] = ("PRESS", "НАЖАТИЕ"),
        [TextId.TurnLeft] = ("TURN LEFT", "ПОВОРОТ ВЛЕВО"),
        [TextId.TurnRight] = ("TURN RIGHT", "ПОВОРОТ ВПРАВО"),
        [TextId.Previous] = ("<< PREV", "<< НАЗАД"),
        [TextId.PlayPause] = ("PLAY / PAUSE", "ИГРАТЬ / ПАУЗА"),
        [TextId.Next] = ("NEXT >>", "ДАЛЬШЕ >>"),
        [TextId.VolumeDown] = ("VOL -", "ТИШЕ"),
        [TextId.Mute] = ("MUTE", "БЕЗ ЗВУКА"),
        [TextId.VolumeUp] = ("VOL +", "ГРОМЧЕ"),
        [TextId.Media] = ("MEDIA", "МЕДИА"),
        [TextId.Offline] = ("OFFLINE", "НЕ ЗАПУЩЕНО"),
        [TextId.Ready] = ("Ready. This window does not change existing Windows shortcuts.", "Готово. Это окно не меняет действующие хоткеи Windows."),
        [TextId.NoSignal] = ("NO SIGNAL", "НЕТ СИГНАЛА"),
        [TextId.InputError] = ("INPUT ERROR: {0}", "ОШИБКА ВВОДА: {0}"),
        [TextId.ProfileError] = ("PROFILE ERROR: {0}", "ОШИБКА ПРОФИЛЯ: {0}"),
        [TextId.LanguageError] = ("COULD NOT SAVE LANGUAGE: {0}", "НЕ УДАЛОСЬ СОХРАНИТЬ ЯЗЫК: {0}"),
        [TextId.InputUnavailable] = ("Keyboard input is unavailable in this window.", "Ввод с клавиатуры недоступен в этом окне."),
        [TextId.WaitFor] = ("WAITING FOR {0}  //  Esc to cancel", "ЖДЁМ СИГНАЛ: {0}  //  Esc для отмены"),
        [TextId.CaptureReadOnly] = ("Capture is read-only. An existing background helper may still handle the same input.", "Запись не выполняет действие. Фоновый помощник может перехватить тот же сигнал."),
        [TextId.CaptureTimeout] = ("No signal received. Press Capture and try again.", "Сигнал не получен. Нажми «Записать» и попробуй снова."),
        [TextId.FocusLost] = ("Capture cancelled because the window lost focus.", "Запись отменена: окно потеряло фокус."),
        [TextId.Cancelled] = ("Capture cancelled.", "Запись отменена."),
        [TextId.CaptureIdle] = ("CAPTURE IDLE", "ОЖИДАНИЕ ЗАПИСИ"),
        [TextId.Captured] = ("CAPTURED {0} -> {1}  //  {2}", "ЗАПИСАНО: {0} -> {1}  //  {2}"),
        [TextId.DeviceInput] = ("DEVICE INPUT", "СИГНАЛ УСТРОЙСТВА"),
        [TextId.DeviceUnknown] = ("WINDOWS KEY, DEVICE UNKNOWN", "КЛАВИША WINDOWS, УСТРОЙСТВО НЕ ОПРЕДЕЛЕНО"),
        [TextId.CapturedStatus] = ("Captured in memory. Save profile to keep this assignment.", "Сигнал записан. Сохрани профиль, чтобы оставить привязку."),
        [TextId.Seen] = ("SEEN {0} / {1} / {2:HH:mm:ss.fff}  //  PREVIEW ONLY", "ПОЛУЧЕНО: {0} / {1} / {2:HH:mm:ss.fff}  //  ТОЛЬКО ПРОСМОТР"),
        [TextId.UnsupportedKey] = ("This key cannot be calibrated as a standalone knob signal.", "Эту клавишу нельзя записать как отдельный сигнал крутилки."),
        [TextId.Duplicate] = ("Already assigned to {0}. Try a different knob action.", "Сигнал уже назначен: {0}. Попробуй другое движение крутилки."),
        [TextId.TargetListError] = ("TARGET LIST ERROR: {0}", "ОШИБКА СПИСКА ПРИЛОЖЕНИЙ: {0}"),
        [TextId.SelectedTarget] = ("Target: {0}. Save profile to keep it.", "Выбрано: {0}. Сохрани профиль, чтобы запомнить выбор."),
        [TextId.Saved] = ("PROFILE SAVED // local only", "ПРОФИЛЬ СОХРАНЁН // локально"),
        [TextId.SaveError] = ("SAVE ERROR: {0}", "ОШИБКА СОХРАНЕНИЯ: {0}"),
        [TextId.ActionError] = ("ACTION ERROR: {0}", "ОШИБКА ДЕЙСТВИЯ: {0}"),
        [TextId.NoTarget] = ("NO TARGET: the selected application is not running.", "Выбранное приложение не запущено."),
        [TextId.NoStream] = ("NO STREAM: start audio in the selected application first.", "Нет звукового потока. Запусти звук в выбранном приложении."),
        [TextId.AudioUpdated] = ("OK: audio sessions updated: {0}.", "Готово. Изменено аудиосессий: {0}."),
        [TextId.NoMedia] = ("NO MEDIA: the selected application has no controllable media session.", "У выбранного приложения нет управляемой медиасессии."),
        [TextId.Ambiguous] = ("AMBIGUOUS: multiple media sessions match this application.", "Найдено несколько медиасессий. Команда не отправлена."),
        [TextId.Unavailable] = ("The selected player does not offer that action now.", "Эта команда сейчас недоступна в плеере."),
        [TextId.Declined] = ("The player declined the action.", "Плеер не принял команду."),
        [TextId.ActionSent] = ("OK: command sent to {0}.", "Команда отправлена в {0}."),
        [TextId.BackgroundOn] = ("BACKGROUND ACTIVE / {0}", "В ФОНЕ / {0}"),
        [TextId.BackgroundPaused] = ("BACKGROUND PAUSED", "ФОНОВОЕ УПРАВЛЕНИЕ НА ПАУЗЕ"),
        [TextId.BackgroundCalibrating] = ("BACKGROUND PAUSED DURING CAPTURE", "ФОНОВЫЕ БИНДЫ ПРИОСТАНОВЛЕНЫ НА ВРЕМЯ ЗАПИСИ"),
        [TextId.BackgroundIncomplete] = ("BACKGROUND OFF / save all three signals and the target", "ФОН ВЫКЛ / сохрани три сигнала и целевое приложение"),
        [TextId.BackgroundUnsupported] = ("BACKGROUND OFF / {0}: use F13-F24 or dedicated media keys", "ФОН ВЫКЛ / {0}: используй F13–F24 или медиаклавиши"),
        [TextId.BackgroundConflict] = ("BACKGROUND OFF / hotkey unavailable: {0}", "ФОН ВЫКЛ / хоткей недоступен: {0}"),
        [TextId.BackgroundError] = ("BACKGROUND ERROR / {0}", "ОШИБКА ФОНОВОГО РЕЖИМА / {0}"),
        [TextId.BackgroundExited] = ("BACKGROUND STOPPED", "ФОНОВОЕ УПРАВЛЕНИЕ ОСТАНОВЛЕНО"),
        [TextId.TrayOpen] = ("Open Keyboard Knob", "Открыть Keyboard Knob"),
        [TextId.TrayPause] = ("Pause hotkeys", "Приостановить хоткеи"),
        [TextId.TrayResume] = ("Resume hotkeys", "Возобновить хоткеи"),
        [TextId.TrayExit] = ("Exit", "Выйти"),
        [TextId.GestureSection] = ("[03 / GESTURE ACTIONS]", "[03 / ДЕЙСТВИЯ КРУТИЛКИ]"),
        [TextId.GestureHint] = ("Double-click: 280 ms. Hold: 550 ms. Save profile to apply.", "Двойной клик: 280 мс. Удержание: 550 мс. Чтобы применить, сохрани профиль."),
        [TextId.SingleClick] = ("SINGLE PRESS", "ОДИНОЧНОЕ НАЖАТИЕ"),
        [TextId.DoubleClick] = ("DOUBLE PRESS", "ДВОЙНОЕ НАЖАТИЕ"),
        [TextId.LongClick] = ("LONG PRESS", "ДОЛГОЕ НАЖАТИЕ"),
        [TextId.NoAction] = ("NO ACTION", "НЕТ ДЕЙСТВИЯ"),
        [TextId.RunFile] = ("RUN FILE / SCRIPT", "ЗАПУСТИТЬ ФАЙЛ / СКРИПТ"),
        [TextId.ConfigureFile] = ("[ FILE ... ]", "[ ФАЙЛ ... ]"),
        [TextId.FileTitle] = ("CUSTOM ACTION // RUN FILE", "ПОЛЬЗОВАТЕЛЬСКОЕ ДЕЙСТВИЕ // ЗАПУСК ФАЙЛА"),
        [TextId.FilePath] = ("Local .exe or .ps1", "Локальный файл .exe или .ps1"),
        [TextId.FileArguments] = ("Arguments (optional)", "Параметры запуска (необязательно)"),
        [TextId.FileHint] = ("Runs under your account, without requesting elevation. PowerShell policy stays unchanged.", "Запускается от твоей учётной записи, без повышения прав. Политика PowerShell не меняется."),
        [TextId.BrowseFile] = ("[ BROWSE ]", "[ ВЫБРАТЬ ]"),
        [TextId.ConfirmFile] = ("[ APPLY ]", "[ ПРИМЕНИТЬ ]"),
        [TextId.CancelFile] = ("[ CANCEL ]", "[ ОТМЕНА ]"),
        [TextId.InvalidFile] = ("Choose an existing local .exe or .ps1 file.", "Выбери существующий локальный файл .exe или .ps1."),
        [TextId.ConfigureBeforeSave] = ("Set the file for every custom action before saving.", "Перед сохранением укажи файл для каждого пользовательского действия."),
        [TextId.ActionSelected] = ("Action changed. Save profile to apply.", "Действие изменено. Сохрани профиль, чтобы применить."),
        [TextId.DataFolder] = ("[ DATA FOLDER ]", "[ ПАПКА ДАННЫХ ]"),
        [TextId.DataFolderError] = ("COULD NOT OPEN DATA FOLDER: {0}", "НЕ УДАЛОСЬ ОТКРЫТЬ ПАПКУ ДАННЫХ: {0}"),
        [TextId.DataFolderOpened] = ("Portable data: {0}", "Данные portable-версии: {0}"),
        [TextId.PresetPlaceholder] = ("CHOOSE A PRESET", "ВЫБРАТЬ ПРЕСЕТ"),
        [TextId.PresetUse] = ("[ APPLY PRESET ]", "[ ПРИМЕНИТЬ ]"),
        [TextId.PresetHint] = ("Presets change actions only. Your target and calibration stay as they are.", "Пресет меняет только действия. Приложение и калибровка остаются прежними."),
        [TextId.PresetApplied] = ("Preset applied to the editor: {0}. Save profile to activate it.", "Пресет «{0}» загружен. Сохрани профиль, чтобы включить его."),
        [TextId.PresetMusic] = ("Music / track control", "Музыка / треки"),
        [TextId.PresetMusicMute] = ("Music / quick mute", "Музыка / быстрый mute"),
        [TextId.PresetVolume] = ("Volume only", "Только громкость"),
        [TextId.PresetMusicDetails] = ("Hold: previous track. Single: play/pause. Double: next. Turn: volume.", "Удержание: предыдущий трек. Клик: пауза. Двойной: следующий. Поворот: громкость."),
        [TextId.PresetMusicMuteDetails] = ("Hold: mute toggle. Single: play/pause. Double: next. Turn: volume.", "Удержание: вкл./выкл. звук. Клик: пауза. Двойной: следующий. Поворот: громкость."),
        [TextId.PresetVolumeDetails] = ("Single: mute toggle. Turn: volume. Double and hold are unassigned.", "Клик: вкл./выкл. звук. Поворот: громкость. Двойной и удержание без действия."),
        [TextId.PresetPersonal] = ("My presets", "Мои пресеты"),
        [TextId.PresetSaveNew] = ("[ SAVE AS PRESET ]", "[ СОХРАНИТЬ КАК ПРЕСЕТ ]"),
        [TextId.PresetUpdate] = ("[ UPDATE ]", "[ ОБНОВИТЬ ]"),
        [TextId.PresetDelete] = ("[ REMOVE ]", "[ УДАЛИТЬ ]"),
        [TextId.PresetName] = ("NAME YOUR PRESET", "НАЗВАНИЕ ПРЕСЕТА"),
        [TextId.PresetNameInvalid] = ("Enter a name from 1 to 48 characters.", "Введи название от 1 до 48 символов."),
        [TextId.PresetNameConflict] = ("You already have a preset with that name.", "У тебя уже есть пресет с таким названием."),
        [TextId.PresetSaved] = ("Saved personal preset: {0}. The active profile has not changed.", "Сохранён личный пресет «{0}». Активный профиль не изменился."),
        [TextId.PresetUpdated] = ("Updated personal preset: {0}. The active profile has not changed.", "Пресет «{0}» обновлён. Активный профиль не изменился."),
        [TextId.PresetRemoved] = ("Removed personal preset: {0}. The active profile has not changed.", "Пресет «{0}» удалён. Активный профиль не изменился."),
        [TextId.PresetError] = ("PERSONAL PRESET ERROR: {0}", "ОШИБКА ЛИЧНЫХ ПРЕСЕТОВ: {0}"),
        [TextId.PresetConfirmRemove] = ("Remove the saved preset \"{0}\"? This does not change the active profile.", "Удалить сохранённый пресет «{0}»? Активный профиль останется прежним."),
        [TextId.PresetConfirmUpdate] = ("Replace the actions in preset \"{0}\" with the actions currently in the editor?", "Заменить действия в пресете «{0}» текущими действиями из редактора?"),
        [TextId.PresetPersonalDetails] = ("A saved copy of your five actions. Applying it never changes the target or keyboard calibration.", "Сохранённая копия пяти действий. Применение не меняет приложение и калибровку."),
        [TextId.TestGesture] = ("[ TEST ]", "[ ТЕСТ ]"),
        [TextId.TestNeedsTarget] = ("Select a target app to test a media action.", "Выбери целевое приложение перед проверкой медиа-действия."),
        [TextId.TestNoAction] = ("This gesture has no action.", "На этот жест не назначено действие."),
        [TextId.CustomStarted] = ("Started: {0}.", "Запущено: {0}."),
        [TextId.TestCustomTitle] = ("TEST LOCAL COMMAND", "ПРОВЕРКА ЛОКАЛЬНОЙ КОМАНДЫ"),
        [TextId.TestCustomConfirm] = ("Run this local file now?\n{0}\n{1}", "Запустить этот локальный файл сейчас?\n{0}\n{1}"),
        [TextId.KeyMute] = ("MEDIA MUTE", "МЕДИА: БЕЗ ЗВУКА"),
        [TextId.KeyVolumeDown] = ("MEDIA VOL-", "МЕДИА: ТИШЕ"),
        [TextId.KeyVolumeUp] = ("MEDIA VOL+", "МЕДИА: ГРОМЧЕ"),
        [TextId.KeyNext] = ("MEDIA NEXT", "МЕДИА: ДАЛЬШЕ"),
        [TextId.KeyPrevious] = ("MEDIA PREV", "МЕДИА: НАЗАД"),
        [TextId.KeyPlay] = ("MEDIA PLAY", "МЕДИА: ИГРАТЬ")
    };
}
