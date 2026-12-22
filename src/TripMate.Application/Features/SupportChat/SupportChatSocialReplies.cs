using System.Text;
using System.Text.RegularExpressions;

namespace TripMate.Application.Features.SupportChat;

internal static class SupportChatSocialReplies
{
    private const string GreetingReply =
        "Chào bạn! Mình là trợ lý TripMate. Bạn muốn tìm tour, khám phá địa điểm, lên kế hoạch hay cần hỗ trợ điều gì?";

    private const string ThankReply =
        "Rất vui được giúp bạn! Bạn cần mình hỗ trợ thêm điều gì không?";

    private const string ChitChatReply =
        "Mình vẫn ở đây! Bạn cần tìm tour, địa điểm hay hỗ trợ gì không?";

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

        // Tiếng Việt — gọi chú ý
        "ê", "ê bạn", "ê tripmate",
        "bạn ơi ơi",
        "cho mình hỏi", "mình hỏi chút", "hỏi chút",
        "xin hỏi", "cho hỏi",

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

    private static readonly HashSet<string> ChitChat = new(StringComparer.Ordinal)
    {
        // Phản ứng tích cực / trung tính
        "oke", "ok", "okê", "okey", "oki", "okie",
        "được", "được rồi", "được thôi", "ừ", "ừ được",
        "hay đấy", "hay", "tuyệt", "tuyệt vời", "quá tốt", "tốt", "tốt quá",
        "good", "great", "nice", "cool", "perfect", "awesome",
        "👌", "😊", "🥰", "😍",

        // Phản hồi ngắn kiểu chit-chat
        "thật không", "thật á", "vậy à", "vậy sao", "ồ", "ồ vậy à",
        "uh", "uhm", "ừm", "hmm", "hm",
        "à", "ah", "oh", "oh ok", "oh oke",
        "ic", "i see",

        // Câu hỏi về bản thân chatbot
        "bạn là ai", "mày là ai", "anh là ai", "em là ai",
        "bạn làm được gì", "bạn có thể làm gì", "tripmate là gì",
        "bạn biết gì", "bạn giúp được gì",
    };

    internal static string? GetReply(string message)
    {
        var text = Regex.Replace(message.Normalize(NormalizationForm.FormC).Trim()
            .TrimEnd('!', '.', ',', '?', '…').Trim().ToLowerInvariant(), @"\s+", " ");
        if (Greetings.Contains(text)) return GreetingReply;
        if (Thanks.Contains(text)) return ThankReply;
        if (ChitChat.Contains(text)) return ChitChatReply;
        var firstWord = text.Split(' ')[0];
        if (Greetings.Contains(firstWord)) return GreetingReply;
        return null;
    }
}