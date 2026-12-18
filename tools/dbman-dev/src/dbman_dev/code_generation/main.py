"""Entry point for regenerating catalog-table models and test data."""

import argparse
import sys

from dbman_dev.cliversion import add_version_argument
from dbman_dev.code_generation import generate_models_and_data, projects
from dbman_dev.code_generation.dialect import SqlDialect


def run_cli() -> None:
    """Run the script from the command line."""

    parser = argparse.ArgumentParser(description="Generate C# entities and test data.")
    add_version_argument(parser)

    parser.add_argument("dialect", choices=[e.value for e in SqlDialect], help="Database dialect.")
    parser.add_argument(
        "schemas", nargs="*", help="Fixture schemas to extract (default: all for the dialect)."
    )

    parser.add_argument(
        "--skip-models", action="store_true", help="Skip generating entities and configurations"
    )
    parser.add_argument("--skip-data", action="store_true", help="Skip generating test data")
    parser.add_argument(
        "--check-image",
        action="append",
        default=[],
        metavar="IMAGE",
        help=(
            "Instead of generating, verify that every catalog read returns the same columns"
            " and types on IMAGE as on the generation image (repeatable)"
        ),
    )

    args = parser.parse_intermixed_args()
    if args.skip_models and args.skip_data:
        parser.error("--skip-models and --skip-data cannot be used together")
    if args.check_image and (args.skip_models or args.skip_data):
        parser.error("--check-image cannot be combined with --skip-models or --skip-data")

    try:
        config = projects.get_config(SqlDialect.parse(args.dialect), args.schemas)
    except ValueError as error:
        parser.error(str(error))

    if args.check_image:
        if config.container_factory is None:
            parser.error(f"--check-image is not supported for {args.dialect}")
        problems = generate_models_and_data.check_images(config, args.check_image)
        for problem in problems:
            print(problem, file=sys.stderr)
        if problems:
            sys.exit(1)
        print(f"Catalog reads match on: {', '.join(args.check_image)}")
        return

    if args.skip_models:
        config.project_config.entity_dir = None
        config.project_config.config_dir = None
    if args.skip_data:
        config.project_config.data_file = None

    generate_models_and_data.run(config)


if __name__ == "__main__":
    run_cli()
