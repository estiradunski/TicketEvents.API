# Ticket Events API

שירות ASP.NET Core 8 (Minimal API) עם SQLite, שמקבל אירועי פניות ממערכת CRM ושומר את המצב הנוכחי של כל פנייה.

## מה הושלם

- ✅ `POST /api/ticket-events`: בדיקת שדות חובה וערכי type/status, שמירת האירוע ועדכון מצב הפנייה.
- ✅ Idempotency: אותו eventId לא משנה נתונים פעמיים, עם אכיפה ברמת מסד הנתונים (Primary Key על `EventId`).
- ✅ `GET /api/tickets/{ticketId}`: מזהה פנייה, לקוח, נושא, סטטוס נוכחי וזמן עדכון אחרון.
- ✅ שמירת מזהי האירועים שעובדו (טבלת `ProcessedEvents`).
- ✅ בדיקה אוטומטית שאותו eventId פעמיים לא יוצר שינוי כפול, ובנוסף בדיקות ולידציה, מקביליות וסדר אירועים.
- ✅ ANSWERS.md (חלק א׳) ו-AI_USAGE.md (חלק ג׳).

**תוצאות:** `dotnet test` על .NET 8: כל 19 הבדיקות עברו. בדיקת המקביליות הורצה 20 פעמים ברצף, וכולן עברו.

**מבנה:** `src/TicketEvents.Api` (השירות), `tests/TicketEvents.Tests` (הבדיקות).

## הרצה

דרישות: .NET 8 SDK.

```bash
# הרצת השירות (יוצר את tickets.db בתיקייה)
dotnet run --project src/TicketEvents.Api --urls http://localhost:5000

# הרצת הבדיקות
dotnet test
```

לבדיקה ידנית אפשר להשתמש בקובץ `src/TicketEvents.Api/TicketEvents.Api.http`, או ב-curl:

```bash
curl -X POST http://localhost:5000/api/ticket-events \
  -H "Content-Type: application/json" \
  -d '{"eventId":"evt-1001","ticketId":"T-501","customerId":"C-100","type":"Created","status":"Open","subject":"Customer cannot log in","occurredAt":"2026-10-20T10:30:00Z"}'

curl http://localhost:5000/api/tickets/T-501
```

## Endpoints

**`POST /api/ticket-events`**

| מצב | קוד | גוף |
|---|---|---|
| האירוע הוחל | 200 | `{"eventId":"...","result":"Applied"}` |
| eventId כבר עובד | 200 | `"result":"Duplicate"` – לא שונה דבר |
| אירוע ישן יותר מהעדכון האחרון | 200 | `"result":"IgnoredStale"` – נרשם, המצב לא שונה |
| שדות חסרים / type או status לא חוקיים | 400 | ValidationProblem עם שגיאה לכל שדה |
| StatusChanged לפנייה שלא קיימת | 422 | |
| Created (eventId חדש) לפנייה שכבר קיימת | 409 | |

אירוע כפול מחזיר 200 ולא שגיאה, כדי שה-CRM לא ימשיך לשלוח אותו שוב.

**`GET /api/tickets/{ticketId}`**: מחזיר `ticketId`, `customerId`, `subject`, `status`, `updatedAt`. אם הפנייה לא קיימת: 404.

## החלטות מימוש

- **Idempotency ברמת מסד הנתונים:** הטבלה `ProcessedEvents` מחזיקה שורה לכל אירוע שעובד, ו-`EventId` הוא ה-Primary Key שלה. רישום האירוע ועדכון הפנייה נעשים בטרנזקציה אחת. אם שתי בקשות עם אותו eventId מגיעות במקביל, מסד הנתונים דוחה את השנייה (unique violation), והקוד מחזיר עליה `Duplicate`.
- **שמירת מזהי האירועים:** לכל אירוע נשמרים ב-`ProcessedEvents` גם `TicketId`, הסוג, הסטטוס, `OccurredAt` ו-`Applied`. כך יש היסטוריה מלאה של כל פנייה.
- **סדר אירועים:** עדכון סטטוס מוחל רק אם `occurredAt` שלו לא ישן מ-`UpdatedAt` של הפנייה. כך אירוע ישן שמגיע באיחור לא דורס מצב חדש יותר.
- **`updatedAt`:** הזמן העסקי (`occurredAt`) של האירוע האחרון שהוחל, ולא שעת השרת.
- **לוגים:** הלוגים נכתבים ב-JSON, ובכל שורת לוג מופיעים `CorrelationId` (מה-header `X-Correlation-Id`, או מזהה חדש שנוצר ומוחזר בתשובה), `EventId` ו-`TicketId`. כך אפשר לעקוב אחרי בקשה אחת לאורך כל הלוגים.
- **ולידציה:** ערכי type ו-status מתקבלים כמחרוזות ונבדקים בהתאמה מדויקת, כדי להחזיר שגיאה ברורה לכל שדה. ב-Created חובה `customerId` ו-`subject`, ו-status הוא Open (או חסר). ב-StatusChanged ה-status חייב להיות InProgress או Resolved.

## בדיקות (`tests/TicketEvents.Tests`)

בדיקות Integration עם `WebApplicationFactory`, שמריצות את ה-API האמיתי מול קובץ SQLite זמני ונפרד לכל בדיקה:

- **אותו eventId פעמיים לא משנה פעמיים:** evt-2 נשלח שוב אחרי שהפנייה כבר Resolved. מוחזר `Duplicate`, הסטטוס נשאר Resolved, ו-evt-2 שמור פעם אחת בלבד.
- Created כפול יוצר פנייה אחת.
- 10 בקשות מקבילות עם אותו eventId: אחת `Applied` ותשע `Duplicate`.
- הוכחה שמסד הנתונים עצמו דוחה שורה שנייה עם אותו EventId.
- GET מחזיר את המצב הנוכחי. 404 לפנייה לא קיימת. 422 ל-StatusChanged בלי Created.
- אירוע ישן שמגיע באיחור לא דורס מצב חדש.
- ולידציה: 9 מקרים לא חוקיים מחזירים 400 עם שגיאה על השדה הנכון, ולא נשמר כלום.
- ה-`X-Correlation-Id` שהלקוח שולח חוזר בתשובה.

## מגבלות / מה הייתי מוסיפה ל-Production

- `EnsureCreated` במקום EF Core Migrations.
- אין אימות זהות (authentication) על ה-endpoint.
- SQLite מתאים למטלה. ב-Production: Oracle, ואת זיהוי ה-unique violation צריך להתאים (ORA-00001).
- אין Outbox, תור או Worker. זה לא נדרש בחלק הזה, והתכנון מתואר ב-ANSWERS.md.
- אין מדיניות שמירה ל-`ProcessedEvents`, ולכן הטבלה גדלה ללא הגבלה. ב-Production הייתי מוחקת או מעבירה לארכיון רשומות ישנות מחלון הניסיונות החוזרים של ה-CRM, למשל 30 יום.
- המעברים בין סטטוסים לא מוגבלים (למשל Resolved → InProgress מותר). הייתי מבררת עם המוצר אם יש לחסום.
