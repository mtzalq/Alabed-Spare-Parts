# مهارات تصميم العابد لقطع الغيار

مكتبة مهارات تصميم مختارة لمشروع **العابد لقطع الغيار** (الاسم الداخلي Rewaq) (تطبيق محاسبة ومخزون، WPF/.NET، واجهة عربية RTL).
اتجمعت واتقرأت في ٩ ديسمبر ٢٠٢٦ من مستودعات مهارات مفتوحة على GitHub.

## إزاي تستخدمها

> هذه الملفات مراجع تصميم للبشر والوكلاء، وليست كود تشغيل ولا تُبنى مع التطبيق. أمثلة Web/Tailwind أو SQL فيها لا تُنسخ حرفيًا إلى WPF/SQLite.

- كل فولدر فيه `SKILL.md` (التعليمات نفسها) ومعاه ملف مرجع بجانبه عند الحاجة.
- وقت تصميم شاشة أو مراجعة واجهة: افتح `SKILL.md` بتاع المهارة المعنية، وبعده المرجع المرتبط بيها.
- المهارات دي مكتوبة لوكلاء الكود (Claude / Copilot / Cursor). تقدر تقراها بنفسك، أو تحطها في `.claude/skills/` في المستودع عشان الوكيل يستخدمها أوتوماتيك.

## المهارات المختارة (٨)

### ١) visual-hierarchy — توزيع الاهتمام
**بتعمل إيه:** بتفصل بين أهمية المعلومة وشكلها. بتحدد إيه اللي المستخدم لازم يشوفه الأول، وإيه اللي يفضل هادي، وبعدين توزّع ده على أكتر من قناة بصرية (حجم، مساحة، لون، تجميع، حركة) بدل ما تخلّي كل حاجة bold وملونة.
**امتى تستخدمها:** أي شاشة فيها رقم مهم + أرقام فرعية + أزرار + بيانات خلفية (زي كارت الربح في الشاشة الرئيسية). وأي وقت تحس إن كل عنصر بينافس التاني على الانتباه.
**المصدر:** https://github.com/rebuildup/design-skills/tree/main/skills/visual-hierarchy
**الملفات:** `SKILL.md` · `visual-hierarchy/visual-hierarchy-reference.md`

### ٢) numeric-typography — الأرقام كعنصر أساسي
**بتعمل إيه:** بتعامَل الرقم حسب وظيفته: رقم بيتقري مرة واحدة (KPI) ≠ عمود أرقام بيتقارن ≠ معرّف فاتورة. بتحدد نوع الأرقام (lining/oldstyle)، عرضها (tabular/proportional)، المحاذاة، مكان العملة والإشارة والنسبة، وتثبيت العرض وقت تحديث القيمة.
**امتى تستخدمها:** كروت الأرباح، جداول الفواتير، التقارير المالية، أي مكان فيه أرقام فوق بعض بتتقارن.
**المصدر:** https://github.com/rebuildup/design-skills/tree/main/skills/numeric-typography
**الملفات:** `SKILL.md` · `numeric-typography/numeric-typography-reference.md`

### ٣) internationalization-design — واجهات عربية RTL
**بتعمل إيه:** بتتعامل مع الاتجاه واللغة كشرط تصميم مش ترجمة في الآخر: base direction، logical start/end بدل left/right، الأيقونات اللي تتعكس واللي ما تتعكسش، الأرقام والتواريخ والعملة حسب الـ locale، والنص المختلط (رقم فاتورة لاتيني جوّه واجهة عربية).
**امتى تستخدمها:** أي شاشة عربية، وأي وقت تضيف عنصر جديد فيه أرقام أو تواريخ أو نص إنجليزي.
**المصدر:** https://github.com/rebuildup/design-skills/tree/main/skills/internationalization-design
**الملفات:** `SKILL.md` · `internationalization-design/internationalization-reference.md`

### ٤) information-density — كمية المعلومات في الشاشة
**بتعمل إيه:** بتحدد إيه اللي لازم يظهر مع بعضه عشان المستخدم يقارن ويشتغل، وإيه اللي يتأجل. الكثافة مش "صغّر الخط وقرّب المسافات"، لكن grouping وhierarchy و disclosure.
**امتى تستخدمها:** شاشات الجداول والقوايم وشاشات التشغيل (المخزون، الفواتير، الأصناف)، وأي طلب من نوع "عايز أشوف أكتر في نفس الشاشة".
**المصدر:** https://github.com/rebuildup/design-skills/tree/main/skills/information-density
**الملفات:** `SKILL.md` · `information-density/information-density-reference.md`

### ٥) fluent-2 — لغة تصميم ويندوز
**بتعمل إيه:** بترجّم معنى الشاشة إلى مفردات Fluent 2 (أدوار المكوّنات، tokens، الكثافة، الحواف، الحركة، الوصولية) من غير ما تقلّد شكل منتجات مايكروسوفت حرفيًا.
**امتى تستخدمها:** تطبيق سطح مكتب على ويندوز زي العابد، عشان الواجهة تبقى مألوفة لمستخدم ويندوز (كيبورد، focus، ألوان النظام، أحجام المكوّنات).
**المصدر:** https://github.com/rebuildup/design-skills/tree/main/skills/fluent-2
**الملفات:** `SKILL.md` · `fluent-2/fluent-system-reference.md`

### ٦) sap-fiori — شاشات الأعمال المؤسسية
**بتعمل إيه:** أنماط تطبيقات الأعمال: list report، object page، worklist، الفلاتر، الأزرار الأساسية، الكثافة، والـ shell.
**امتى تستخدمها:** لما تصمّم شاشة قايمة أصناف أو فاتورة أو تقرير، عشان تتبع أنماط مجرّبة في برامج المحاسبة والمخزون بدل ما تخترع Layout من الصفر.
**المصدر:** https://github.com/rebuildup/design-skills/tree/main/skills/sap-fiori
**الملفات:** `SKILL.md` · `sap-fiori/fiori-system-reference.md`

### ٧) kpi-dashboard-design — كروت المؤشرات والداشبورد
**بتعمل إيه:** هيكل الداشبورد (ملخص تنفيذي → تفاصيل)، اختيار ٥–٧ مؤشرات بس، المقارنة بالفترة السابقة، النِسَب والتغيّر، وترتيب الكروت والأقسام.
**امتى تستخدمها:** الشاشة الرئيسية وكل شاشة فيها أرقام ملخّصة. فيها كمان تحذير مهم: ما تخلطش نسبة مئوية بنقاط مئوية، وحدّد فترة المقارنة لكل كارت.
**المصدر:** https://github.com/sickn33/agentic-awesome-skills/tree/main/skills/kpi-dashboard-design
**الملفات:** `SKILL.md` · `kpi-dashboard-design/implementation-playbook.md` · `kpi-dashboard-design/metric-queries.sql`

### ٨) high-end-visual-design — الذوق البصري والتنفيذ المتقن
**بتعمل إيه:** قواعد ذوق بصري صارمة: ممنوع خطوط افتراضية زي Inter/Arial، ممنوع حدود رمادية عادية وظلال قوية، المساحات واسعة، الكارت متداخل الطبقات (double bezel)، والأزرار pills. مفيدة كـ"فلتر" بعد التصميم.
**امتى تستخدمها:** لما تحس إن الشاشة طلعت "قالب جاهز" أو "شكل AI". خد منها المبادئ بس، لأن أمثلتها مكتوبة لـ Web/Tailwind.
**المصدر:** https://github.com/sickn33/agentic-awesome-skills/tree/main/skills/high-end-visual-design
**الملفات:** `SKILL.md`

## ملاحظة عن WPF/XAML

مفيش مهارة تصميم **WPF/XAML** حقيقية في المستودعات اللي اتفحصت. اللي موجود:
- `thick-client` — أمن سيبراني لتطبيقات سطح المكتب، مش تصميم.
- `avalonia-layout-zafiro` — XAML فعلًا، بس مخصوصة بمكتبة `Zafiro.Avalonia` مش WPF.
- أقرب بديل حقيقي هو `fluent-2` (لغة تصميم ويندوز) + `information-density` (شاشات كثيفة) + `sap-fiori` (شاشات أعمال).

## مهارات اتفحصت وماخدتش مكان في المكتبة

- `ui-ux-pro-max` — قاعدة بيانات كبيرة (٩٦ بالِت ألوان، ٥٧ تنسيق خطوط) لكن أغلبها Web/Tailwind وتوصياتها عامة.
- `anti-slop-design` و`design-taste-frontend` — كويسين، بس Web-first وبنفس فكرة `high-end-visual-design`.
- `design-how-*` — سلسلة قوية لبناء نظام تصميم كامل، مش لشاشة واحدة.
- `layout-system` — مفيدة، بس `information-density` + `visual-hierarchy` بيغطّوا الاحتياج الحالي.

## الترخيص

- مهارات `rebuildup/design-skills`: MIT.
- مهارات `sickn33/agentic-awesome-skills`: الكود MIT، والمحتوى CC BY 4.0.
- الاستخدام الشخصي/التعليمي جائز. لو المشروع هيتوزّع، خد بالك من ذكر المصدر.
