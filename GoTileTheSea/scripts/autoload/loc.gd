extends Node
## Localization: builds the English and Gulf-Arabic translations at runtime,
## installs a UI theme whose font can draw both scripts, and switches locale.
## Use tr("KEY") anywhere; Labels and layout flip to RTL automatically for "ar".

signal language_changed(locale: String)

const SUPPORTED := ["en", "ar"]

var body_font: FontVariation
var title_font: FontVariation
var _theme: Theme

func _ready() -> void:
	_install_translations()
	_install_theme()
	var saved := _load_saved_locale()
	set_language(saved)

func _load_saved_locale() -> String:
	var cfg := ConfigFile.new()
	if cfg.load("user://settings.cfg") == OK:
		var l: String = str(cfg.get_value("general", "locale", ""))
		if l in SUPPORTED:
			return l
	var sys := OS.get_locale_language()
	return "ar" if sys == "ar" else "en"

func current() -> String:
	return TranslationServer.get_locale().substr(0, 2)

func is_rtl() -> bool:
	return current() == "ar"

func set_language(locale: String) -> void:
	if not locale in SUPPORTED:
		locale = "en"
	TranslationServer.set_locale(locale)
	var cfg := ConfigFile.new()
	cfg.load("user://settings.cfg")
	cfg.set_value("general", "locale", locale)
	cfg.save("user://settings.cfg")
	language_changed.emit(locale)

func toggle_language() -> void:
	set_language("ar" if current() == "en" else "en")

func _install_theme() -> void:
	var latin := load("res://assets/fonts/NotoSans-Regular.ttf") as Font
	var latin_bold := load("res://assets/fonts/NotoSans-Bold.ttf") as Font
	var arabic := load("res://assets/fonts/NotoSansArabic-Regular.ttf") as Font
	var arabic_bold := load("res://assets/fonts/NotoSansArabic-Bold.ttf") as Font

	body_font = FontVariation.new()
	body_font.base_font = latin
	var fb: Array[Font] = [arabic]
	body_font.fallbacks = fb

	title_font = FontVariation.new()
	title_font.base_font = latin_bold
	var fbb: Array[Font] = [arabic_bold]
	title_font.fallbacks = fbb

	_theme = Theme.new()
	_theme.default_font = body_font
	_theme.default_font_size = 18
	_theme.set_font("font", "Button", title_font)
	_theme.set_font_size("font_size", "Button", 18)
	get_window().theme = _theme

func _install_translations() -> void:
	_add_locale("en", EN)
	_add_locale("ar", AR)

func _add_locale(locale: String, table: Dictionary) -> void:
	var t := Translation.new()
	t.locale = locale
	for key in table.keys():
		t.add_message(key, table[key])
	TranslationServer.add_translation(t)

# ---------------------------------------------------------------------------
# English
# ---------------------------------------------------------------------------
const EN := {
	# Menu
	"TITLE": "Go Tile the Sea",
	"SUBTITLE": "A proverb, taken literally.",
	"PROVERB_EXPLAIN": "In the Gulf, when your boss is fed up with you, he says \"go tile the sea\": go do something impossible and stop bothering me.\n\nYou took it literally.",
	"PLAY": "Play",
	"CONTINUE": "Continue",
	"NEW_GAME": "New game",
	"LANGUAGE": "Language: English",
	"QUIT": "Quit",
	"CREDITS": "Prototype build. Low-poly sea, cement that never dries fast enough.",
	"RESUME": "Resume",
	"MAIN_MENU": "Main menu",
	"SETTINGS": "Settings",
	"SENSITIVITY": "Mouse sensitivity",
	"SHOP": "Supplier (Tab)",
	"CLOSE": "Close",
	"BUY": "Buy",
	"OWNED": "Owned",
	"NOT_ENOUGH": "Not enough money",
	"CONFIRM_NEW_GAME": "Start over? Your tiled seas will be lost to the waves.",
	"YES": "Yes",
	"NO": "No",
	"PAUSED": "Paused",
	# HUD
	"MONEY": "Money",
	"TILES": "Tiles %d / %d",
	"NEXT_WAVE": "Next wave",
	"TIDE_HIGH": "High tide: deep cells closed",
	"TIDE_LOW": "Low tide: deep cells open",
	"CONTRACT": "Contract",
	"CLIENT": "Client",
	"PROGRESS": "%d / %d m²",
	"HINT_PLACE": "Left click: place tile",
	"HINT_CEMENT": "Right click: cement it before the wave",
	"HINT_REFILL": "E: refill tiles from the pallet",
	"HINT_SHOP": "Tab: supplier",
	"HINT_SWIM": "You are swimming. Space to climb out.",
	"HINT_ROW": "Shift + click: lay a whole row (tile lifter)",
	"HINT_BREAKWATER": "B: drop a breakwater (%d left)",
	"STYLE": "Pattern",
	"LOST_TILES": "Lost tiles: %d",
	"STORM": "STORM! Breakwaters won't hold. Cement everything now.",
	"WHALE": "A whale came up under your tiles.",
	"SHIP_CRASH": "A ship just drove through your work.",
	"CONTRACT_COMPLETE": "Contract complete",
	"PAYOUT": "Payout: %d",
	"BONUS_PATTERN": "Pattern bonus: +%d",
	"FINE": "Lost-tile fine: -%d",
	"NEXT_CONTRACT": "Next contract",
	"NEXT_SEA": "Travel to the next sea",
	"SEA_COMPLETE": "Sea complete",
	"SCORE": "Score",
	"ENDING_TITLE": "The last meter",
	"ENDING_BODY": "You tiled the last meter. The sea is a floor now.\n\nA new message arrives from the boss:\n\n\"Great work. New client. They want a sea. Go dig one.\"",
	"ENDING_CONTINUE": "Fine. To the Ocean.",
	"OUT_OF_TILES": "Out of tiles. Refill at the pallet (E).",
	"NO_MONEY_WORKERS": "Your workers want to be paid. They are sitting down.",
	"TOO_DEEP": "Too deep at high tide. Wait for the tide to drop.",
	"CORAL_PROTECTED": "Coral. Do not tile the coral.",
	"SWIMMING_NO_PLACE": "You can't tile while swimming. Buy a boat.",
	"NEED_CEMENT_FIRST": "Loose tile. Cement it or the wave takes it.",
	"REFILLED": "Tiles refilled.",
	"WORKERS_HIRED": "Workers: %d",
	"ENDLESS": "Endless",
	"OCEAN_SCORE": "Ocean contracts finished: %d",
	# Seas
	"SEA_1_NAME": "The Neighbors' Pool",
	"SEA_1_DESC": "Calm water. Learn the trade before the real sea.",
	"SEA_2_NAME": "Khobar Beach",
	"SEA_2_DESC": "Light waves. Beachgoers have opinions.",
	"SEA_3_NAME": "The Arabian Gulf",
	"SEA_3_DESC": "Tides open and close the deep cells. The heat dries cement fast.",
	"SEA_4_NAME": "The Red Sea",
	"SEA_4_DESC": "Coral reefs you are not allowed to cover. Big contracts.",
	"SEA_5_NAME": "The Ocean",
	"SEA_5_DESC": "It does not end. That is the point.",
	# Upgrades
	"UPG_BOAT_NAME": "Small boat",
	"UPG_BOAT_DESC": "Carry 20 tiles and tile from the water.",
	"UPG_DRYER_NAME": "Fast cement dryer",
	"UPG_DRYER_DESC": "Cement dries in half the time.",
	"UPG_BREAKWATER_NAME": "Breakwaters (x3)",
	"UPG_BREAKWATER_DESC": "Drop rock lines that shield everything behind them from normal waves.",
	"UPG_LIFTER_NAME": "Tile lifter",
	"UPG_LIFTER_DESC": "Lay a full row of five tiles at once. Longer reach.",
	"UPG_WORKER_NAME": "Hire a worker",
	"UPG_WORKER_DESC": "A worker tiles the contract area on his own. Costs 1 per tile in wages.",
	"UPG_SHIP_NAME": "Automated tiling ship",
	"UPG_SHIP_DESC": "Tiles and cements rows by itself while you supervise.",
	# Contracts
	"CON_POOL_NAME": "Tile the pool floor",
	"CON_POOL_CLIENT": "The neighbors",
	"CON_WALKWAY_NAME": "A walkway to the island",
	"CON_WALKWAY_CLIENT": "Abu Fahad (refuses to pay for a boat)",
	"CON_PADEL_NAME": "Padel court on the sea",
	"CON_PADEL_CLIENT": "A groom, wedding is Thursday",
	"CON_SMART_NAME": "A smart tiled sea",
	"CON_SMART_CLIENT": "A startup (Series A)",
	"CON_PARKING_NAME": "Parking lot, mid-sea",
	"CON_PARKING_CLIENT": "The municipality",
	"CON_PROMENADE_NAME": "Promenade around the reef",
	"CON_PROMENADE_CLIENT": "A resort",
	"CON_LASTMETER_NAME": "The last meter",
	"CON_LASTMETER_CLIENT": "Everyone, apparently",
	"CON_OCEAN_NAME": "Ocean plot #%d",
	"CON_OCEAN_CLIENT": "Unknown client",
	# Boss / narrator
	"BOSS_0": "Boss: Where are you? I said go tile the sea, not actually... wait. Are you doing it?",
	"BOSS_1": "Boss: Someone sent me a video of you cementing the pool. Stop. Actually, the neighbors paid. Keep going.",
	"BOSS_2": "Boss: Abu Fahad called. He walked to the island. He is... pleased. I do not know how to feel.",
	"BOSS_3": "Boss: You are on TikTok. People are calling you the Sea Tiler. I am not angry anymore. I am confused.",
	"BOSS_4": "Boss: The municipality wants parking. In the sea. Because of you. Fine. Invoice them properly.",
	"BOSS_5": "Boss: A resort. A RESORT. Do not touch the coral or we both go to jail.",
	"BOSS_6": "Boss: I came by the beach today. People are building houses on your tiles. I'm proud of you, you lunatic.",
	"BOSS_7": "Boss: New client. They want a sea. Go dig one.",
	"VISIT_0": "Beachgoer: Is this allowed?",
	"VISIT_1": "Beachgoer: My cousin does tiles too, he's cheaper.",
	"VISIT_2": "Kid: Can I jump on it? ...can I jump on it NOW?",
	"VISIT_3": "Beachgoer: You missed a spot. The whole sea, basically.",
	"VISIT_4": "Beachgoer: Honestly? Nice grout.",
	"VISIT_5": "Fisherman: Where am I supposed to fish now?",
	# Styles
	"STYLE_0": "Classic",
	"STYLE_1": "Najdi",
	"STYLE_2": "Hijazi",
	"STYLE_3": "Gulf stripes",
	"WELCOME_SEA": "Welcome to %s",
	"REQUESTED_PATTERN": "Requested pattern: %s",
}

# ---------------------------------------------------------------------------
# Arabic (Gulf dialect)
# ---------------------------------------------------------------------------
const AR := {
	"TITLE": "بلط البحر",
	"SUBTITLE": "روح بلط البحر... قال وأنا رحت.",
	"PROVERB_EXPLAIN": "مديرك زعل وقال لك \"روح بلط البحر\".\n\nوأنت أخذت الكلام حرفيا.",
	"PLAY": "العب",
	"CONTINUE": "كمل",
	"NEW_GAME": "لعبة جديدة",
	"LANGUAGE": "اللغة: العربية",
	"QUIT": "خروج",
	"CREDITS": "نسخة أولية. بحر Low-poly وأسمنت ما يجف بسرعة أبدا.",
	"RESUME": "رجوع للعبة",
	"MAIN_MENU": "القائمة الرئيسية",
	"SETTINGS": "الإعدادات",
	"SENSITIVITY": "حساسية الماوس",
	"SHOP": "المورد (Tab)",
	"CLOSE": "إغلاق",
	"BUY": "اشتر",
	"OWNED": "عندك",
	"NOT_ENOUGH": "الفلوس ما تكفي",
	"CONFIRM_NEW_GAME": "تبدأ من جديد؟ الموج بيشيل كل بلاطك.",
	"YES": "إيه",
	"NO": "لا",
	"PAUSED": "اللعبة موقفة",
	"MONEY": "الفلوس",
	"TILES": "بلاط %d / %d",
	"NEXT_WAVE": "الموجة الجاية",
	"TIDE_HIGH": "مد: الخانات العميقة مقفلة",
	"TIDE_LOW": "جزر: الخانات العميقة مفتوحة",
	"CONTRACT": "العقد",
	"CLIENT": "الزبون",
	"PROGRESS": "%d / %d م²",
	"HINT_PLACE": "زر الماوس الأيسر: حط بلاطة",
	"HINT_CEMENT": "زر الماوس الأيمن: ثبتها بالأسمنت قبل الموجة",
	"HINT_REFILL": "E: عبّ بلاط من الطبلية",
	"HINT_SHOP": "Tab: المورد",
	"HINT_SWIM": "أنت تسبح. اضغط Space عشان تطلع.",
	"HINT_ROW": "Shift + كليك: صف كامل (رافعة البلاط)",
	"HINT_BREAKWATER": "B: نزّل كاسر أمواج (باقي %d)",
	"STYLE": "النقشة",
	"LOST_TILES": "بلاط ضايع: %d",
	"STORM": "عاصفة! كواسر الأمواج ما تنفع. ثبّت كل شي الحين.",
	"WHALE": "حوت طلع من تحت بلاطك.",
	"SHIP_CRASH": "سفينة توها مرت فوق شغلك.",
	"CONTRACT_COMPLETE": "خلص العقد",
	"PAYOUT": "الدفعة: %d",
	"BONUS_PATTERN": "مكافأة النقشة: +%d",
	"FINE": "غرامة البلاط الضايع: -%d",
	"NEXT_CONTRACT": "العقد الجاي",
	"NEXT_SEA": "سافر للبحر الجاي",
	"SEA_COMPLETE": "خلص البحر",
	"SCORE": "النقاط",
	"ENDING_TITLE": "آخر متر",
	"ENDING_BODY": "بلطت آخر متر. البحر صار أرضية.\n\nجاتك رسالة جديدة من المدير:\n\n\"شغل ممتاز. زبون جديد. يبون بحر. روح انبش لهم واحد.\"",
	"ENDING_CONTINUE": "خلاص. على المحيط.",
	"OUT_OF_TILES": "خلص البلاط. عبّ من الطبلية (E).",
	"NO_MONEY_WORKERS": "العمال يبون رواتبهم. قاعدين.",
	"TOO_DEEP": "عميق وقت المد. انتظر الجزر.",
	"CORAL_PROTECTED": "شعاب مرجانية. ممنوع تبلط فوقها.",
	"SWIMMING_NO_PLACE": "ما تقدر تبلط وأنت تسبح. اشتر قارب.",
	"NEED_CEMENT_FIRST": "بلاطة سايبة. ثبتها وإلا الموج يشيلها.",
	"REFILLED": "عبيت البلاط.",
	"WORKERS_HIRED": "العمال: %d",
	"ENDLESS": "بدون نهاية",
	"OCEAN_SCORE": "عقود المحيط المنجزة: %d",
	"SEA_1_NAME": "حوض بيت الجيران",
	"SEA_1_DESC": "ماء هادي. تعلم الصنعة قبل البحر الحقيقي.",
	"SEA_2_NAME": "شاطئ الخبر",
	"SEA_2_DESC": "موج خفيف، والزوار يعلقون.",
	"SEA_3_NAME": "الخليج العربي",
	"SEA_3_DESC": "المد والجزر يفتحون ويقفلون الخانات العميقة. والحر يجفف الأسمنت بسرعة.",
	"SEA_4_NAME": "البحر الأحمر",
	"SEA_4_DESC": "شعاب مرجانية ممنوع تغطيها. وعقود كبيرة.",
	"SEA_5_NAME": "المحيط",
	"SEA_5_DESC": "ما ينتهي. وهذا المقصود.",
	"UPG_BOAT_NAME": "قارب صغير",
	"UPG_BOAT_DESC": "تشيل 20 بلاطة وتبلط من فوق الماء.",
	"UPG_DRYER_NAME": "مجفف أسمنت سريع",
	"UPG_DRYER_DESC": "الأسمنت يجف في نص الوقت.",
	"UPG_BREAKWATER_NAME": "كواسر أمواج (3)",
	"UPG_BREAKWATER_DESC": "خطوط صخور تحمي كل شي وراها من الموج العادي.",
	"UPG_LIFTER_NAME": "رافعة بلاط",
	"UPG_LIFTER_DESC": "تحط صف كامل من خمس بلاطات بمرة. ومدى أطول.",
	"UPG_WORKER_NAME": "وظّف عامل",
	"UPG_WORKER_DESC": "عامل يبلط منطقة العقد لحاله. راتبه 1 عن كل بلاطة.",
	"UPG_SHIP_NAME": "سفينة تبليط آلية",
	"UPG_SHIP_DESC": "تبلط وتثبت صفوف لحالها وأنت تشرف.",
	"CON_POOL_NAME": "بلّط أرضية الحوض",
	"CON_POOL_CLIENT": "الجيران",
	"CON_WALKWAY_NAME": "ممشى للجزيرة",
	"CON_WALKWAY_CLIENT": "أبو فهد (ما يبي يدفع قارب)",
	"CON_PADEL_NAME": "ملعب بادل فوق البحر",
	"CON_PADEL_CLIENT": "عريس، العرس الخميس",
	"CON_SMART_NAME": "بحر ذكي مبلط",
	"CON_SMART_CLIENT": "شركة ناشئة (جولة A)",
	"CON_PARKING_NAME": "مواقف سيارات وسط البحر",
	"CON_PARKING_CLIENT": "البلدية",
	"CON_PROMENADE_NAME": "ممشى حول الشعاب",
	"CON_PROMENADE_CLIENT": "منتجع",
	"CON_LASTMETER_NAME": "آخر متر",
	"CON_LASTMETER_CLIENT": "الكل، على ما يبدو",
	"CON_OCEAN_NAME": "قطعة محيط رقم %d",
	"CON_OCEAN_CLIENT": "زبون مجهول",
	"BOSS_0": "المدير: وينك؟ قلت لك روح بلط البحر مو إنك فعلا... لحظة. أنت تبلط؟",
	"BOSS_1": "المدير: أحد أرسل لي مقطع وأنت تسمنت الحوض. وقف. لا، الجيران دفعوا. كمل.",
	"BOSS_2": "المدير: أبو فهد اتصل. مشى للجزيرة. وهو... مبسوط. ما أدري وش أحس.",
	"BOSS_3": "المدير: أنت في تيك توك. الناس يسمونك مبلط البحر. ما أنا زعلان، أنا محتار.",
	"BOSS_4": "المدير: البلدية تبي مواقف. في البحر. بسببك. طيب. سوّ لهم فاتورة صح.",
	"BOSS_5": "المدير: منتجع. منتجع! لا تلمس الشعاب وإلا نروح السجن أنا وأنت.",
	"BOSS_6": "المدير: مريت الشاطئ اليوم. الناس يعمرون بيوت فوق بلاطك. أنا فخور فيك يا مجنون.",
	"BOSS_7": "المدير: زبون جديد. يبون بحر. روح انبش لهم واحد.",
	"VISIT_0": "زائر: هذا مسموح؟",
	"VISIT_1": "زائر: ولد عمي يبلط بعد، وأرخص.",
	"VISIT_2": "ولد: أقدر أنط فوقه؟ ...الحين أقدر؟",
	"VISIT_3": "زائر: فاتك مكان. البحر كله يعني.",
	"VISIT_4": "زائر: بصراحة؟ الروبة حلوة.",
	"VISIT_5": "صياد: وين أصيد الحين؟",
	"STYLE_0": "كلاسيك",
	"STYLE_1": "نجدي",
	"STYLE_2": "حجازي",
	"STYLE_3": "خطوط خليجية",
	"WELCOME_SEA": "حياك في %s",
	"REQUESTED_PATTERN": "النقشة المطلوبة: %s",
}
