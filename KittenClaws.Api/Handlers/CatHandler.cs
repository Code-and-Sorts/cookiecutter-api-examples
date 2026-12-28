namespace KittenClaws.Api.Handlers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using KittenClaws.Api.Interfaces;
using KittenClaws.Api.Utils;

public class CatHandler(ICatController controller) : IResourceHandler
{
    private readonly ICatController _controller = controller;

    public string Endpoint => "cats";

    public async Task HandleAsync(HttpContext context, string? id)
    {
        var request = context.Request;
        var response = context.Response;
        using var deadline = RequestDeadline.Start(context.RequestAborted);

        switch (request.Method, id)
        {
            case ("GET", string itemId):
                await response.WriteJsonAsync(StatusCodes.Status200OK, await _controller.GetAsync(itemId, deadline.Token));
                return;
            case ("GET", null):
                await response.WriteJsonAsync(StatusCodes.Status200OK, await _controller.GetListAsync(request.Query["limit"].ToString(), deadline.Token));
                return;
            case ("POST", null):
                await response.WriteJsonAsync(StatusCodes.Status201Created, await _controller.CreateAsync(request.Body, UserIds.From(request), deadline.Token));
                return;
            case ("PATCH", string itemId):
                await response.WriteJsonAsync(StatusCodes.Status200OK, await _controller.UpdateAsync(itemId, request.Body, UserIds.From(request), deadline.Token));
                return;
            case ("DELETE", string itemId):
                await response.WriteJsonAsync(StatusCodes.Status200OK, await _controller.DeleteAsync(itemId, UserIds.From(request), deadline.Token));
                return;
            default:
                await response.WriteErrorAsync(StatusCodes.Status405MethodNotAllowed, ErrorMessages.MethodNotAllowed);
                return;
        }
    }
}
