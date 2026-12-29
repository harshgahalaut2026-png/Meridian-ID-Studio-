# Phase 2 designer audit (by reading code; nothing run)

Read in full: DesignEditor (sides, selection, history, clipboard, grouping, locking, layers order, align, distribute).
Read in part: DesignCanvas input and drawing. Not read line by line: DesignerViewModel, DesignerView.xaml.

Fixed: undo/redo during a drag; copying an empty selection wiped the clipboard; guides stayed after shrinking
the card; a guide under an object or handle captured the click.

Behaviour to decide on (unchanged): moving or deleting a group skips its locked members; hide/show and
ungroup skip locked objects, including the locked background (unlock it first).

Superseded by PHASE_2_FINAL_AUDIT.md, which lists the current limitations.
