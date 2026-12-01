namespace NYCDEPChatbot.Core.Localization;

public enum SystemMessageKind
{
    OutOfScope,
    InsufficientEvidence,
    Error,
    Greeting,
}

/// <summary>
/// Built-in translations of fixed system messages. Using static text (rather than generating it) keeps refusals
/// deterministic and testable. Languages without a built-in entry use the analyzer's model translation, then English.
/// </summary>
public static class LocalizedMessages
{
    private const string Home = "https://www.nyc.gov/site/dep/index.page";

    private static readonly Dictionary<string, Dictionary<SystemMessageKind, string>> Messages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            [SystemMessageKind.OutOfScope] = "I can only answer questions about the New York City Department of Environmental Protection using information from its official website. Please ask a question related to NYC DEP.",
            [SystemMessageKind.InsufficientEvidence] = $"I couldn't verify an answer to that question using the official NYC DEP website content available to me. Please check {Home} directly.",
            [SystemMessageKind.Error] = "Sorry, something went wrong while processing your question. Please try again in a moment.",
            [SystemMessageKind.Greeting] = "Hello! I'm the NYC DEP AI Assistant. I can answer questions about NYC drinking water, water bills, wastewater, environmental protection programs, and other DEP services using information from the official NYC DEP website. What would you like to know?",
        },
        ["es"] = new()
        {
            [SystemMessageKind.OutOfScope] = "Solo puedo responder preguntas sobre el Departamento de Protección Ambiental de la Ciudad de Nueva York (NYC DEP) usando información de su sitio web oficial. Por favor, haga una pregunta relacionada con el NYC DEP.",
            [SystemMessageKind.InsufficientEvidence] = $"No pude verificar una respuesta a esa pregunta con el contenido del sitio web oficial del NYC DEP disponible para mí. Consulte directamente {Home}.",
            [SystemMessageKind.Error] = "Lo sentimos, se produjo un error al procesar su pregunta. Inténtelo de nuevo en unos momentos.",
            [SystemMessageKind.Greeting] = "¡Hola! Soy el Asistente de IA del NYC DEP. Puedo responder preguntas sobre el agua potable, las facturas de agua, las aguas residuales, los programas de protección ambiental y otros servicios del DEP de la Ciudad de Nueva York, usando información de su sitio web oficial. ¿Qué le gustaría saber?",
        },
        ["fr"] = new()
        {
            [SystemMessageKind.OutOfScope] = "Je peux uniquement répondre aux questions concernant le Département de la protection de l'environnement de la ville de New York (NYC DEP) à l'aide des informations de son site web officiel. Veuillez poser une question liée au NYC DEP.",
            [SystemMessageKind.InsufficientEvidence] = $"Je n'ai pas pu vérifier de réponse à cette question à partir du contenu du site web officiel du NYC DEP dont je dispose. Veuillez consulter directement {Home}.",
            [SystemMessageKind.Error] = "Désolé, une erreur s'est produite lors du traitement de votre question. Veuillez réessayer dans quelques instants.",
            [SystemMessageKind.Greeting] = "Bonjour ! Je suis l'assistant IA du NYC DEP. Je peux répondre à vos questions sur l'eau potable, les factures d'eau, les eaux usées, les programmes de protection de l'environnement et les autres services du DEP de New York, à partir des informations de son site web officiel. Que souhaitez-vous savoir ?",
        },
        ["hi"] = new()
        {
            [SystemMessageKind.OutOfScope] = "मैं केवल न्यूयॉर्क सिटी डिपार्टमेंट ऑफ एनवायरनमेंटल प्रोटेक्शन (NYC DEP) से संबंधित प्रश्नों के उत्तर उसकी आधिकारिक वेबसाइट की जानकारी का उपयोग करके दे सकता हूँ। कृपया NYC DEP से संबंधित प्रश्न पूछें।",
            [SystemMessageKind.InsufficientEvidence] = $"मैं अपने पास उपलब्ध NYC DEP की आधिकारिक वेबसाइट की सामग्री से इस प्रश्न के उत्तर की पुष्टि नहीं कर सका। कृपया सीधे {Home} देखें।",
            [SystemMessageKind.Error] = "क्षमा करें, आपके प्रश्न को संसाधित करते समय कुछ गड़बड़ी हुई। कृपया कुछ देर बाद फिर से प्रयास करें।",
            [SystemMessageKind.Greeting] = "नमस्ते! मैं NYC DEP AI असिस्टेंट हूँ। मैं NYC DEP की आधिकारिक वेबसाइट की जानकारी का उपयोग करके न्यूयॉर्क शहर के पेयजल, पानी के बिल, अपशिष्ट जल, पर्यावरण संरक्षण कार्यक्रमों और DEP की अन्य सेवाओं के बारे में प्रश्नों के उत्तर दे सकता हूँ। आप क्या जानना चाहेंगे?",
        },
        ["gu"] = new()
        {
            [SystemMessageKind.OutOfScope] = "હું ફક્ત ન્યૂયોર્ક સિટી ડિપાર્ટમેન્ટ ઑફ એન્વાયર્નમેન્ટલ પ્રોટેક્શન (NYC DEP) વિશેના પ્રશ્નોના જવાબ તેની સત્તાવાર વેબસાઇટની માહિતીનો ઉપયોગ કરીને આપી શકું છું. કૃપા કરીને NYC DEP સંબંધિત પ્રશ્ન પૂછો.",
            [SystemMessageKind.InsufficientEvidence] = $"મારી પાસે ઉપલબ્ધ NYC DEP ની સત્તાવાર વેબસાઇટની સામગ્રીમાંથી હું આ પ્રશ્નના જવાબની ચકાસણી કરી શક્યો નથી. કૃપા કરીને સીધા {Home} જુઓ.",
            [SystemMessageKind.Error] = "માફ કરશો, તમારા પ્રશ્નની પ્રક્રિયા કરતી વખતે કંઈક ખોટું થયું. કૃપા કરીને થોડી વાર પછી ફરી પ્રયાસ કરો.",
            [SystemMessageKind.Greeting] = "નમસ્તે! હું NYC DEP AI સહાયક છું. હું NYC DEP ની સત્તાવાર વેબસાઇટની માહિતીનો ઉપયોગ કરીને ન્યૂયોર્ક શહેરના પીવાના પાણી, પાણીના બિલ, ગંદા પાણી, પર્યાવરણ સંરક્ષણ કાર્યક્રમો અને DEP ની અન્ય સેવાઓ વિશેના પ્રશ્નોના જવાબ આપી શકું છું. તમે શું જાણવા માંગો છો?",
        },
        ["zh"] = new()
        {
            [SystemMessageKind.OutOfScope] = "我只能根据纽约市环境保护局（NYC DEP）官方网站上的信息回答与该局相关的问题。请提出与 NYC DEP 相关的问题。",
            [SystemMessageKind.InsufficientEvidence] = $"我无法根据我可用的 NYC DEP 官方网站内容核实该问题的答案。请直接访问 {Home}。",
            [SystemMessageKind.Error] = "抱歉，处理您的问题时出现错误。请稍后再试。",
            [SystemMessageKind.Greeting] = "您好！我是 NYC DEP AI 助手。我可以根据纽约市环境保护局官方网站上的信息，回答有关纽约市饮用水、水费账单、污水处理、环境保护项目以及其他 DEP 服务的问题。请问您想了解什么？",
        },
        ["ar"] = new()
        {
            [SystemMessageKind.OutOfScope] = "يمكنني فقط الإجابة عن الأسئلة المتعلقة بإدارة حماية البيئة في مدينة نيويورك (NYC DEP) باستخدام المعلومات الواردة في موقعها الرسمي. يُرجى طرح سؤال يتعلق بـ NYC DEP.",
            [SystemMessageKind.InsufficientEvidence] = $"لم أتمكن من التحقق من إجابة لهذا السؤال باستخدام محتوى الموقع الرسمي لـ NYC DEP المتاح لدي. يُرجى زيارة {Home} مباشرةً.",
            [SystemMessageKind.Error] = "عذرًا، حدث خطأ أثناء معالجة سؤالك. يُرجى المحاولة مرة أخرى بعد قليل.",
            [SystemMessageKind.Greeting] = "مرحبًا! أنا المساعد الذكي لـ NYC DEP. يمكنني الإجابة عن أسئلتك حول مياه الشرب وفواتير المياه ومياه الصرف الصحي وبرامج حماية البيئة وخدمات DEP الأخرى في مدينة نيويورك، باستخدام المعلومات الواردة في موقعها الرسمي. ماذا تود أن تعرف؟",
        },
        ["bn"] = new()
        {
            [SystemMessageKind.OutOfScope] = "আমি শুধুমাত্র নিউ ইয়র্ক সিটি ডিপার্টমেন্ট অফ এনভায়রনমেন্টাল প্রোটেকশন (NYC DEP)-এর অফিসিয়াল ওয়েবসাইটের তথ্য ব্যবহার করে এ সম্পর্কিত প্রশ্নের উত্তর দিতে পারি। অনুগ্রহ করে NYC DEP সম্পর্কিত একটি প্রশ্ন জিজ্ঞাসা করুন।",
            [SystemMessageKind.InsufficientEvidence] = $"আমার কাছে থাকা NYC DEP-এর অফিসিয়াল ওয়েবসাইটের তথ্য দিয়ে আমি এই প্রশ্নের উত্তর যাচাই করতে পারিনি। অনুগ্রহ করে সরাসরি {Home} দেখুন।",
            [SystemMessageKind.Error] = "দুঃখিত, আপনার প্রশ্নটি প্রক্রিয়া করার সময় একটি সমস্যা হয়েছে। অনুগ্রহ করে কিছুক্ষণ পরে আবার চেষ্টা করুন।",
            [SystemMessageKind.Greeting] = "নমস্কার! আমি NYC DEP AI সহকারী। আমি NYC DEP-এর অফিসিয়াল ওয়েবসাইটের তথ্য ব্যবহার করে নিউ ইয়র্ক সিটির পানীয় জল, জলের বিল, বর্জ্য জল, পরিবেশ সুরক্ষা কর্মসূচি এবং DEP-এর অন্যান্য পরিষেবা সম্পর্কে প্রশ্নের উত্তর দিতে পারি। আপনি কী জানতে চান?",
        },
        ["ur"] = new()
        {
            [SystemMessageKind.OutOfScope] = "میں صرف نیویارک سٹی ڈیپارٹمنٹ آف انوائرمنٹل پروٹیکشن (NYC DEP) سے متعلق سوالات کے جواب اس کی سرکاری ویب سائٹ کی معلومات کی بنیاد پر دے سکتا ہوں۔ براہ کرم NYC DEP سے متعلق سوال پوچھیں۔",
            [SystemMessageKind.InsufficientEvidence] = $"میں اپنے پاس دستیاب NYC DEP کی سرکاری ویب سائٹ کے مواد سے اس سوال کے جواب کی تصدیق نہیں کر سکا۔ براہ کرم براہ راست {Home} ملاحظہ کریں۔",
            [SystemMessageKind.Error] = "معذرت، آپ کے سوال پر کارروائی کے دوران کوئی خرابی پیش آ گئی۔ براہ کرم تھوڑی دیر بعد دوبارہ کوشش کریں۔",
            [SystemMessageKind.Greeting] = "السلام علیکم! میں NYC DEP اے آئی اسسٹنٹ ہوں۔ میں NYC DEP کی سرکاری ویب سائٹ کی معلومات کی بنیاد پر نیویارک شہر کے پینے کے پانی، پانی کے بلوں، گندے پانی، ماحولیاتی تحفظ کے پروگراموں اور DEP کی دیگر خدمات کے بارے میں سوالات کے جواب دے سکتا ہوں۔ آپ کیا جاننا چاہیں گے؟",
        },
        ["ru"] = new()
        {
            [SystemMessageKind.OutOfScope] = "Я могу отвечать только на вопросы о Департаменте охраны окружающей среды Нью-Йорка (NYC DEP), используя информацию с его официального сайта. Пожалуйста, задайте вопрос, связанный с NYC DEP.",
            [SystemMessageKind.InsufficientEvidence] = $"Мне не удалось подтвердить ответ на этот вопрос с помощью доступных мне материалов официального сайта NYC DEP. Пожалуйста, посетите {Home}.",
            [SystemMessageKind.Error] = "Извините, при обработке вашего вопроса произошла ошибка. Пожалуйста, повторите попытку через некоторое время.",
            [SystemMessageKind.Greeting] = "Здравствуйте! Я ИИ-помощник NYC DEP. Я могу ответить на вопросы о питьевой воде, счетах за воду, сточных водах, природоохранных программах и других услугах DEP в Нью-Йорке, используя информацию с официального сайта. Что вы хотели бы узнать?",
        },
        ["ko"] = new()
        {
            [SystemMessageKind.OutOfScope] = "저는 뉴욕시 환경보호국(NYC DEP)의 공식 웹사이트 정보를 사용하여 NYC DEP 관련 질문에만 답변할 수 있습니다. NYC DEP와 관련된 질문을 해 주세요.",
            [SystemMessageKind.InsufficientEvidence] = $"제가 이용할 수 있는 NYC DEP 공식 웹사이트 내용으로는 이 질문에 대한 답변을 확인할 수 없었습니다. {Home} 를 직접 확인해 주세요.",
            [SystemMessageKind.Error] = "죄송합니다. 질문을 처리하는 중 오류가 발생했습니다. 잠시 후 다시 시도해 주세요.",
            [SystemMessageKind.Greeting] = "안녕하세요! 저는 NYC DEP AI 어시스턴트입니다. NYC DEP 공식 웹사이트의 정보를 사용하여 뉴욕시 식수, 수도 요금, 하수, 환경 보호 프로그램 및 기타 DEP 서비스에 관한 질문에 답변해 드립니다. 무엇이 궁금하신가요?",
        },
    };

    public static bool HasLanguage(string? languageCode) => Messages.ContainsKey(LanguageInfo.Normalize(languageCode));

    public static IReadOnlyCollection<string> SupportedLanguages => Messages.Keys;

    /// <summary>Returns the built-in message, else the supplied model translation, else English.</summary>
    public static string Get(SystemMessageKind kind, string? languageCode, string? modelTranslation = null)
    {
        if (Messages.TryGetValue(LanguageInfo.Normalize(languageCode), out var table) && table.TryGetValue(kind, out var text))
        {
            return text;
        }

        return string.IsNullOrWhiteSpace(modelTranslation) ? Messages["en"][kind] : modelTranslation.Trim();
    }
}
