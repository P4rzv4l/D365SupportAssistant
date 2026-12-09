namespace D365Assistant.Core.Models.Incident;

/// <summary>
/// Ordem de exibição das prioridades. Os códigos do CRM não seguem a gravidade
/// (Alta = 1, Normal = 2, Baixa = 3, Urgente = 419500000), então ordenar pelo
/// código diretamente coloca a Alta no fim da lista.
/// </summary>
public static class PriorityOrder
{
    public const int Urgent = 419500000;
    public const int High = 1;
    public const int Normal = 2;
    public const int Low = 3;

    /// <summary>0 = mais grave. Sem prioridade vai por último.</summary>
    public static int Rank(int? priorityCode) => priorityCode switch
    {
        Urgent => 0,
        High => 1,
        Normal => 2,
        Low => 3,
        _ => 4,
    };
}
