"""Initialize the selected fixture projects and generate their catalog outputs."""

import dbman_dev.code_generation.containers as dbc
import dbman_dev.code_generation.project_generator as pg
import dbman_dev.code_generation.projects as p


def _exec_checked(
    container: dbc.DbContainerBase, command: list[str], workdir: str | None = None
) -> None:
    result = container.exec_run(command, workdir=workdir)
    if result.exit_code != 0:
        output = result.output.decode("utf-8", errors="replace")
        raise RuntimeError(
            f"Initialization command {command!r} failed with exit code {result.exit_code}:\n{output}"
        )


def _initialize(container: dbc.DbContainerBase, inits: list[p.DbInitialization]) -> None:
    for item in inits:
        _exec_checked(container, ["rm", "-rf", "/InitialSchemas"])
        _exec_checked(container, ["mkdir", "-p", "/InitialSchemas"])
        container.upload_file(source_path=str(item.source_path), target_path="/InitialSchemas")
        for init_script in item.initialization_scripts:
            _exec_checked(
                container,
                ["bash", "-e", "-o", "pipefail", init_script],
                workdir="/InitialSchemas/Init",
            )


def run(config: p.RuntimeConfig) -> None:
    """Generate outputs using one connection and one container lifecycle."""
    try:
        config.container.start()
        config.container.connect()
        if config.project_config.data_file is not None:
            _initialize(config.container, config.inits)
        generator = pg.ProjectGenerator(
            config.project_config, config.container, config.type_mapper
        )
        generator.generate()
    finally:
        config.container.stop()


def check_images(config: p.RuntimeConfig, images: list[str]) -> list[str]:
    """Compare every catalog read on other server images with the generation image.

    Models are resolved against the generation image, as for generation. Each other image
    is initialized with the same fixtures, and every read (catalog projections and recorded
    queries) must run there and return the same column names and types. Nothing is written.
    Returns one message per mismatch.
    """
    if config.container_factory is None:
        raise ValueError(f"{config.dialect.value}: image checks are not supported")

    generator = pg.ProjectGenerator(config.project_config, config.container, config.type_mapper)
    try:
        config.container.start()
        config.container.connect()
        _initialize(config.container, config.inits)
        models = generator.get_models()
        expected = generator.describe_reads(config.container, models)
    finally:
        config.container.stop()

    problems: list[str] = []
    for image in images:
        container = config.container_factory(image)
        try:
            container.start()
            container.connect()
            _initialize(container, config.inits)
            actual = generator.describe_reads(container, models)
        finally:
            container.stop()

        for read, columns in expected.items():
            if actual[read] != columns:
                problems.append(f"{image}: {read} returned {actual[read]}, expected {columns}")
    return problems
