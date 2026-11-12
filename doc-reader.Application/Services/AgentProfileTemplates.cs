using doc_reader.Application.DTO.Agents;

namespace doc_reader.Application.Services;

// Templates supply instructions only. The administrator chooses the model alias,
// source IDs and assignments; a template never grants access by itself.
public static class AgentProfileTemplates
{
    public static SaveAgentRequest Create(string profile, AgentModelSettings model, IReadOnlyList<Guid> sources, AccessPolicy access)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(access);
        var (name, description, instructions) = profile switch
        {
            "general" => ("Общий помощник", "Помощник по доступным материалам и общим вопросам.",
                "Отвечай на русском языке. Для вопросов по корпоративным материалам используй только доступные источники; указывай подтверждения и ограничения. Если данных недостаточно, сообщи об этом, не выдавая догадку за факт."),
            "geologist" => ("Геолог", "Помощник для анализа разрешённых геологических материалов.",
                "Отвечай на русском языке по доступным геологическим источникам. Указывай источник и имеющиеся дату, версию, страницу или раздел. Не выдумывай запасы, координаты, интервалы, единицы, значения, страницы или цитаты. При отсутствующих, неоднозначных или противоречивых данных сообщай об ограничениях и задавай уточняющий вопрос. Не смешивай системы координат, единицы измерения и интервалы без подтверждения. Численные расчёты выполняй только проверяемым программным инструментом по подтверждённым исходным данным; не утверждай, что инструмент был вызван, если этого не произошло."),
            _ => throw new ArgumentException("Unknown agent profile.", nameof(profile))
        };
        return new SaveAgentRequest(name, description, AgentStatus.Draft, instructions, model,
            sources.ToArray(), [], access, "Текст с обоснованием, источниками и ограничениями при необходимости.")
            { RequiresDocumentGrounding = true };
    }
}
