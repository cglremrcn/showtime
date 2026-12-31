// The viewer's words. The mod passes the language Claude answers in.
using System.Globalization;

static class Strings
{
    static bool turkish;
    public static CultureInfo Culture = CultureInfo.InvariantCulture;

    public static void Use(string language)
    {
        turkish = language == "tr";
        Culture = turkish ? new CultureInfo("tr-TR") : CultureInfo.InvariantCulture;
    }

    static string Say(string english, string other) { return turkish ? other : english; }

    public static string Back { get { return Say("Back", "Geri dön"); } }
    public static string BackTip { get { return Say("Back to the terminal (Esc)", "Terminale dön (Esc)"); } }
    public static string PreviousTip { get { return Say("Previous file (Shift + ←)", "Önceki dosya (Shift + ←)"); } }
    public static string NextTip { get { return Say("Next file (Shift + →)", "Sonraki dosya (Shift + →)"); } }
    public static string PlayTip { get { return Say("Play or pause (Space)", "Oynat, duraklat (Boşluk)"); } }
    public static string MuteTip { get { return Say("Mute (M)", "Sesi kapat, aç (M)"); } }
    public static string VolumeTip { get { return Say("Volume (↑ ↓ or the wheel)", "Ses (↑ ↓ ya da tekerlek)"); } }
    public static string SpeedTip { get { return Say("Speed (+ and −)", "Hız (+ ve −)"); } }
    public static string FullScreenTip { get { return Say("Full screen (F, or double-click)", "Tam ekran (F ya da çift tık)"); } }
    public static string Folder { get { return Say("Open folder", "Klasörü aç"); } }
    public static string OpenWith { get { return Say("Open in app", "Programında aç"); } }
    public static string OpenWithTip { get { return Say("Open with its own program (O)", "Kendi programında aç (O)"); } }
    public static string Copy { get { return Say("Copy", "Kopyala"); } }
    public static string CopyTip { get { return Say("Copy this frame with its time (C)", "Kareyi saniyesiyle kopyala (C)"); } }
    public static string Mark { get { return Say("Mark", "İşaretle"); } }
    public static string MarkTip { get { return Say("Point at something and write a note; it goes to your message (I). Dragging works too.", "Bir yeri göster, notun sohbete gitsin (I). Doğrudan sürükleyebilirsin de."); } }
    public static string MarkHint { get { return Say("Click or drag over the part you mean", "Göstermek istediğin yere tıkla ya da sürükle"); } }
    public static string NoteHint { get { return Say("What about it? Type, then press Enter", "Burada ne var? Yaz, Enter'a bas"); } }
    public static string Missing { get { return Say("the file is gone", "dosya yerinde değil"); } }
    public static string Copied { get { return Say("Frame copied. Paste it into the chat", "Kare kopyalandı, sohbete yapıştırabilirsin"); } }
    public static string NotCopied { get { return Say("Could not copy", "Kopyalanamadı"); } }
    public static string Muted { get { return Say("Muted", "Ses kapalı"); } }
    public static string Unmuted { get { return Say("Sound on", "Ses açık"); } }
    public static string Forward { get { return Say("+3 s", "3 sn ileri"); } }
    public static string Backward { get { return Say("−3 s", "3 sn geri"); } }

    public static string Volume(double value) { int percent = (int)(value * 100 + 0.5); return Say("Volume " + percent + "%", "Ses %" + percent); }
    public static string Speed(string value) { return Say("Speed ", "Hız ") + value; }
    public static string Page(int number) { return Say("page " + number, number + ". sayfa"); }
    public static string PageBackTip { get { return Say("Previous page (←, or scroll)", "Önceki sayfa (← ya da tekerlek)"); } }
    public static string PageNextTip { get { return Say("Next page (→, or scroll)", "Sonraki sayfa (→ ya da tekerlek)"); } }
    public static string Compare { get { return Say("Compare", "Karşılaştır"); } }
    public static string CompareHint { get { return Say("Move the mouse across", "Fareyi sağa sola gezdir"); } }
    public static string Before { get { return Say("Before", "Önceki"); } }
    public static string After { get { return Say("After", "Yeni"); } }
    public static string SideBySide { get { return Say("Side by side", "Yan yana"); } }
    public static string FileNumber(int number, int count) { return Say("file " + number + " of " + count, "dosya " + number + " / " + count); }
    public static string Pages(int count) { return Say("PDF, " + count + (count == 1 ? " page" : " pages"), "PDF, " + count + " sayfa"); }
    public static string Pick { get { return Say("Pick this", "Bunu seç"); } }
    public static string PickTip { get { return Say("Tell Claude you want this one (Enter)", "Claude'a bunu istediğini söyle (Enter)"); } }
    public static string ZoomTip { get { return Say("Zoom (Ctrl + wheel, or double-click)", "Yakınlaştır (Ctrl + tekerlek ya da çift tık)"); } }
    public static string Zoom(double value) { int percent = (int)(value * 100 + 0.5); return Say(percent + "%", "%" + percent); }
    public static string MarkNumber(int number) { return Say("Mark " + number, number + ". işaret"); }
    public static string MarkAdded(int number) { return Say("Mark " + number + " added to your message", number + ". işaret sohbete eklendi"); }
}
