using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class RuleEditor
    {
        enum Kind { Text, Number, Date, Flag }
        static readonly (string Key,string Name,Kind Kind)[] fields =
        [
            ("title","Song name",Kind.Text), ("artist","Artist",Kind.Text), ("album","Album",Kind.Text),
            ("albumArtist","Album artist",Kind.Text), ("genre","Genre",Kind.Text), ("format","Format",Kind.Text),
            ("year","Year",Kind.Number), ("duration","Length in seconds",Kind.Number),
            ("bitRate","Bit rate in kbps",Kind.Number), ("playCount","Play count",Kind.Number),
            ("rating","Rating",Kind.Number), ("dateAdded","Date added",Kind.Date),
            ("lastPlayed","Last played",Kind.Date), ("favorite","Favorite",Kind.Flag),
            ("downloaded","Downloaded",Kind.Flag), ("compilation","Compilation",Kind.Flag)
        ];

        static (string Key,string Name)[] Operators(Kind kind) => kind switch
        {
            Kind.Text => [("contains","contains"),("notContains","doesn't contain"),("is","is"),("isNot","is not"),
                ("startsWith","begins with"),("endsWith","ends with")],
            Kind.Number => [("is","is"),("isNot","is not"),("greater","is greater than"),("less","is less than"),("inRange","is in range")],
            Kind.Date => [("inLast","is in the last"),("notInLast","isn't in the last"),("is","is"),("isNot","is not"),
                ("greater","is after"),("less","is before"),("inRange","is in range")],
            _ => [("isTrue","is true"),("isFalse","is false")]
        };

        static ComboBox Choice(string title,string[] items,int selected,double width)
        {
            var combo = new ComboBox { ItemsSource = items,SelectedIndex = Math.Max(0,selected),Width = width,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(combo,title);
            return combo;
        }

        static NumberBox Number(string title,double value,double width,Action<double> change)
        {
            var number = new NumberBox { Value = value,Minimum = 0,Width = width,MinWidth = 0 };
            number.ValueChanged += (_,e) => { if (double.IsFinite(e.NewValue)) change(e.NewValue); };
            AutomationProperties.SetName(number,title);
            return number;
        }

        static CalendarDatePicker Day(long value,Action<double> change)
        {
            var date = new CalendarDatePicker { MinWidth = 114,Width = 142,DateFormat = "{year.full}-{month.integer(2)}-{day.integer(2)}",
                Date = value is > -2208988800 and < 7258118400 ? DateTimeOffset.FromUnixTimeSeconds(value).ToLocalTime() : DateTimeOffset.Now };
            date.DateChanged += (_,e) => { if (e.NewDate is { } current) change(current.ToUnixTimeSeconds()); };
            AutomationProperties.SetName(date,"Rule date");
            return date;
        }

        Grid Field(RuleTerm term,Action<RuleTerm> change,Action remove)
        {
            var choose = Choice("Field",fields.Select(f => f.Name).ToArray(),Array.FindIndex(fields,x => x.Key == term.Field),compact ? 115 : 144);
            var operation = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
            var values = new Grid();
            var removeButton = IconButton(Glyph("\uE738",14),"Remove rule",remove);
            var header = Layout(false,(choose,false),(operation,false),(new Grid(),true),(removeButton,false));
            header.ColumnSpacing = 6;
            void Value()
            {
                var kind = fields[choose.SelectedIndex].Kind;
                values.Children.Clear();
                values.Visibility = kind == Kind.Flag ? Visibility.Collapsed : Visibility.Visible;
                if (kind == Kind.Text)
                {
                    var text = new TextBox { Text = term.Text,PlaceholderText = "Value",MinWidth = 75 };
                    AutomationProperties.SetName(text,"Rule text");
                    text.TextChanging += (_,_) => change(term = term with { Text = text.Text });
                    values.Children.Add(text);
                }
                else if (kind != Kind.Flag)
                {
                    bool relative = term.Op is "inLast" or "notInLast";
                    bool range = term.Op == "inRange";
                    bool date = kind == Kind.Date && !relative;
                    void First(double v) => change(term = term with { Number = v });
                    void Last(double v) => change(term = term with { Number2 = v });
                    var row = Row(date ? Day((long)term.Number,First) : Number("Rule value",term.Number,range ? 86 : 100,First));
                    if (range)
                    {
                        row.Children.Add(Label("to",13,true));
                        row.Children.Add(date ? Day((long)term.Number2,Last) : Number("End of range",term.Number2,86,Last));
                    }
                    if (relative) row.Children.Add(Label("days",13,true));
                    values.Children.Add(row);
                }
                bool wrap = compact || kind == Kind.Date && term.Op == "inRange";
                Grid.SetRow(values,wrap ? 1 : 0);
                Grid.SetColumn(values,wrap ? 0 : 2);
                Grid.SetColumnSpan(values,wrap ? 4 : 1);
            }
            void Operator()
            {
                var kind = fields[choose.SelectedIndex].Kind;
                var options = Operators(kind);
                var op = Choice("Operator",options.Select(p => p.Name).ToArray(),Array.FindIndex(options,p => p.Key == term.Op),142);
                operation.Content = op;
                op.SelectionChanged += (_,_) =>
                {
                    if (op.SelectedIndex < 0) return;
                    string key = options[op.SelectedIndex].Key;
                    if (kind == Kind.Date && (term.Op is "inLast" or "notInLast") != (key is "inLast" or "notInLast"))
                    {
                        double today = DateTimeOffset.Now.ToUnixTimeSeconds();
                        term = term with { Number = key is "inLast" or "notInLast" ? 30 : today,Number2 = today };
                    }
                    change(term = term with { Op = key });
                    Value();
                };
                Value();
            }
            choose.SelectionChanged += (_,_) =>
            {
                if (choose.SelectedIndex < 0) return;
                var field = fields[choose.SelectedIndex];
                var previous = fields.FirstOrDefault(x => x.Key == term.Field);
                term = previous.Kind == field.Kind ? term with { Field = field.Key } :
                    new(field.Key,Operators(field.Kind)[0].Key,Number:field.Kind == Kind.Date ? 30 : 0);
                change(term);
                Operator();
            };
            header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            header.RowSpacing = 6;
            header.Children.Add(values);
            Operator();
            return header;
        }
    }
}
