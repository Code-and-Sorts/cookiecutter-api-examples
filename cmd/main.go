// Command main runs the function locally; set FUNCTION_TARGET=api to serve it at every path.
package main

import (
	"log/slog"

	"github.com/GoogleCloudPlatform/functions-framework-go/funcframework"

	// Registers the "api" function.
	_ "kittenclaws"
	"kittenclaws/utils"
)

func main() {
	port := utils.Getenv("PORT", "8080")

	slog.Info("Listening for requests", "port", port)
	utils.ExitOnError("Server stopped", funcframework.Start(port))
}
