using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Встроенная справка: памятка по режимам, потокам, управлению мышью и горячим клавишам.</summary>
public sealed class HelpWindow : Window
{
    public HelpWindow()
    {
        Title = "Помощь";
        Icon = App.AppIcon;
        Width = 680;
        Height = 620;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x14, 0x17, 0x1C));
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        var cardBg = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        var cardBorder = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41));
        var keyBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
        var textBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        var stack = new StackPanel { Margin = new Thickness(16) };

        void Section(string heading, params (string Key, string Desc)[] rows)
        {
            var inner = new StackPanel();
            inner.Children.Add(new TextBlock
            {
                Text = heading, FontSize = 15, FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8),
            });

            foreach (var (key, desc) in rows)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var k = new TextBlock
                {
                    Text = key, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.SemiBold,
                    Foreground = keyBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0),
                };
                var d = new TextBlock { Text = desc, Foreground = textBrush, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(d, 1);
                row.Children.Add(k);
                row.Children.Add(d);
                inner.Children.Add(row);
            }

            stack.Children.Add(new Border
            {
                Background = cardBg, BorderBrush = cardBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(0), Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12), Child = inner,
            });
        }

        Section("Общие клавиши и навигация по карте",
            ("P или ~", "Переключить режим плеера / редактирования"),
            ("1–7, Q–U, A–J, Z–M", "Быстрый выбор страницы (настраивается в «Настройки»)"),
            ("Shift + 1..5", "Быстрый выбор проектов 1–5"),
            ("Ctrl + S", "Сохранить текущий проект"),
            ("Ctrl + R", "Сбросить затемнение уже сыгранных блоков"),
            ("Средняя кнопка мыши", "Перемещение карты (перетаскиванием)"),
            ("Колесо / Shift+колесо", "Прокрутка карты по вертикали / по горизонтали"),
            ("Ctrl + колесо", "Масштаб карты (запоминается для каждой страницы)"));

        Section("Режим плеера (выступление)",
            ("ЛКМ по блоку", "Запустить в основном потоке (заменяет предыдущий или с кроссфейдом)"),
            ("ПКМ по играющему блоку", "Пауза / продолжение основного потока с фейдом"),
            ("ПКМ по пустому месту", "Остановить основной поток с фейдом (ЛКМ по пустоте безопасен для возврата фокуса)"),
            ("Shift + ЛКМ по блоку", "Запустить в дополнительном потоке (несколько звуков сразу)"),
            ("Shift + ПКМ", "По блоку — пауза / продолжение блока с фейдом; по пустому месту — стоп доп. потока с фейдом"),
            ("Ctrl + ЛКМ по блоку", "Запустить в цикличном потоке (бесшовный повтор)"),
            ("Ctrl + ПКМ", "По блоку — пауза / продолжение блока с фейдом; по пустому месту — стоп цикличного потока с фейдом"),
            ("Пробел (+ Shift / Ctrl)", "Пауза / продолжение всего потока (основного / доп. / цикличного) с фейдом"),
            ("↑ / ↓ (+ Shift / Ctrl)", "Громкость ±5% основного / доп. / цикличного потока"),
            ("← / → (+ Shift / Ctrl)", "Скорость ±1% основного / доп. / цикличного потока"),
            ("Esc", "Аварийная мгновенная остановка всех потоков без фейда"));

        Section("Режим редактирования",
            ("Клик / рамка", "Выделение блоков (Shift добавляет, Ctrl переключает)"),
            ("Перетаскивание / угол", "Перемещение выделенных / изменение размера (Shift — у всех)"),
            ("ПКМ по блоку / карте", "Меню блока (правка, цвет, выравнивание, рамка) или карты"),
            ("Рамки-зоны на карте", "Тянуть заголовок — двигать рамку (с Shift — вместе с блоками внутри); двойной клик — переименовать"),
            ("Пробел", "Прослушать блок под курсором (или остановить превью)"),
            ("↑ / ↓", "Громкость устройства редактора ±5%"),
            ("Tab", "Показать файл блока под курсором в Проводнике"),
            ("Ctrl + Z / Ctrl + Y", "Отмена / повтор (также Ctrl + Shift + Z)"),
            ("Ctrl + A, C, X, V / Del", "Выделить всё, копировать, вырезать, вставить, удалить"),
            ("Ctrl + N / Ctrl + T", "Новый проект / новая страница"),
            ("Drag & Drop", "Перетащить файлы или папки на карту; перетащить вкладки страниц"));

        Section("Эффекты, репетиция и проекты",
            ("ПКМ по ползунку эффекта", "Точный ввод числового значения параметра"),
            ("Репетиция: перетащить кнопку", "Перетащить «Репетиция» ЛКМ на любой блок — открыть его в репетиции"),
            ("Репетиция: ЛКМ / ПКМ", "Перемотка по волне / выделение отрезка A–B"),
            ("Репетиция: A, B, Home", "Переход на метку A, B или в начало; ← → ±1 с (с Shift ±5 с)"),
            ("Проекты: Проверить звуки", "Проверка наличия всех аудиофайлов на всех страницах проекта"),
            ("Проекты: Найти звуки…", "Автоматический поиск и перепривязка потерянных файлов по папке"),
            ("Проекты: Экспорт…", "Экспорт одним файлом (.muro) или сборка звуков в подпапку рядом с проектом"),
            ("Проекты: Импорт…", "Импорт архивов MuroPlayer (.muro) и проектов a51PrankPlayer (.mpj51 / .pj51; также Drag & Drop)"),
            ("Шапка: шкала громкости", "Клик по индикатору громкости в верхней строке открывает/закрывает микшер"));

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = stack,
        };
        WindowChromeHelper.Apply(this, allowMinimize: true, closeOnEscape: true);
    }
}
