using System.Text;
using System.Text.RegularExpressions;

namespace TripMate.Application.Features.SupportChat;

internal static class SupportChatSocialReplies
{
    private const string GreetingReply =
        "Chào bạn! Mình là trợ lý TripMate. Bạn muốn tìm tour, khám phá địa điểm, lên kế hoạch hay cần hỗ trợ điều gì?";

    private const string ThankReply =
        "Rất vui được giúp bạn! Bạn cần mình hỗ trợ thêm điều gì không?";

    // Exact-match greetings after normalization (FormC → trim → lowercase → collapse whitespace).
    private static readonly HashSet<string> Greetings = new(StringComparer.Ordinal)
    {
        // Vietnamese — formal & informal
        "xin chào", "xin chao",
        "chào", "chao",
        "chào bạn", "chao ban",
        "chào tripmate", "xin chào tripmate",
        "chào buổi sáng", "chào buổi chiều", "chào buổi tối",
        "alo", "alo tripmate",
        "bạn ơi", "này",

        // hi / hey / yo và các biến thể gần giống
        "hi", "hi tripmate", "hi 👋", "👋",
        "hi xin chào", "hi xin chao",
        "hey", "hey tripmate", "hey there",
        "yo", "yo tripmate",

        // hello và các biến thể phát âm gần giống
        "hello", "hello tripmate",
        "helo", "heloo", "helloo", "hellooo", "hellloo", "helllo",
        "hllo", "heelo", "helou",
        "hiya", "hiya tripmate",
        "howdy", "howdy tripmate",
        "g'day", "gday",

        // sup / what's up
        "sup", "sup tripmate",
        "what's up", "whats up", "wassup", "wazzup", "whasup",

        // Lời chào buổi ngày tiếng Anh
        "good morning", "good afternoon", "good evening", "good day",
        "gm", "good morning tripmate",

        // Tiếng Pháp
        "bonjour", "bonjour tripmate", "salut", "salut tripmate", "bonsoir",

        // Tiếng Tây Ban Nha / Bồ Đào Nha / Ý
        "hola", "hola tripmate", "ciao", "ciao tripmate", "oi", "olá", "ola",

        // Tiếng Hàn / Nhật / Trung
        "안녕", "안녕하세요", "konnichiwa", "こんにちは", "ni hao", "nihao", "nǐ hǎo",

        // Emoji lời chào
        "👋", "🙋", "🙋‍♂️", "🙋‍♀️",
    };

    private static readonly HashSet<string> Thanks = new(StringComparer.Ordinal)
    {
        // Vietnamese
        "cảm ơn", "cam on",
        "cảm ơn bạn", "cam on ban",
        "cảm ơn nhiều", "cam on nhieu",
        "cảm ơn rất nhiều", "cảm ơn tripmate",
        "thanks", "thank you", "thank you so much", "thanks a lot", "thx", "ty",
        // Các ngôn ngữ khác
        "merci", "gracias", "danke", "grazie", "obrigado", "obrigada",
        "спасибо",
        // Emoji
        "👍", "🙏", "🙏🙏",
    };

    internal static string? GetReply(string message)
    {
        var text = Regex.Replace(message.Normalize(NormalizationForm.FormC).Trim()
            .TrimEnd('!', '.', ',', '?', '…').Trim().ToLowerInvariant(), @"\s+", " ");
        if (Greetings.Contains(text)) return GreetingReply;
        if (Thanks.Contains(text)) return ThankReply;
        return null;
    }
}