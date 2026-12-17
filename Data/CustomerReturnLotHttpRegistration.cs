namespace QuanLyKho.Data;

public static class CustomerReturnLotHttpRegistration
{
    public static IServiceCollection AddCustomerReturnLotHttp(this IServiceCollection services)
    {
        services.AddScoped<LotCustomerReturnDraftService>();
        services.AddScoped<LotSupplierReturnDraftService>();
        services.AddScoped<ReturnLotHttpGate>();
        return services;
    }
}
